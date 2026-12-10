// Quantum cognition v2 engine in Rust: a line-for-line port of NfsCore's
// QuantumCognition / QuantumMath (TsRecommend), so numbers can be checked
// against the C# implementation on identical input.
// Usage: quantum-core-rs <fixture.json>  (same JSON shape the C# harness emits)
// Output: JSON array of evaluations, one per query.
use chrono::{DateTime, Datelike, FixedOffset, Timelike};
use serde::{Deserialize, Serialize};
use std::collections::HashMap;
use std::io::{BufRead, Write};
use std::path::Path;
use unicode_normalization::UnicodeNormalization;

#[derive(Clone, Copy, Default)]
struct QDensity { x: f64, y: f64, z: f64 }
#[derive(Clone, Copy)]
struct QAxis { x: f64, y: f64, z: f64 }
const INTEREST: QAxis = QAxis { x: 0.0, y: 0.0, z: 1.0 };
const ALLOCATION: QAxis = QAxis { x: 1.0, y: 0.0, z: 0.0 };

impl QDensity {
    fn prior() -> Self { QDensity { x: 0.75f64.sqrt(), y: 0.0, z: 0.5 } }
    fn probability(&self, n: QAxis) -> f64 { ((1.0 + self.x * n.x + self.y * n.y + self.z * n.z) / 2.0).clamp(0.0, 1.0) }
    fn observe(&self, n: QAxis, outcome: i32, strength: f64) -> Self {
        let eta = strength.clamp(0.0, 0.95);
        let v = self.x * n.x + self.y * n.y + self.z * n.z;
        let den = 1.0 + outcome as f64 * eta * v;
        let k = (1.0 - eta * eta).sqrt();
        QDensity {
            x: (k * (self.x - v * n.x) + (v + outcome as f64 * eta) * n.x) / den,
            y: (k * (self.y - v * n.y) + (v + outcome as f64 * eta) * n.y) / den,
            z: (k * (self.z - v * n.z) + (v + outcome as f64 * eta) * n.z) / den,
        }
    }
    fn precess(&self, phase: f64) -> Self { let (c, s) = (phase.cos(), phase.sin()); QDensity { x: self.x * c - self.y * s, y: self.x * s + self.y * c, z: self.z } }
    fn rotate_y(&self, angle: f64) -> Self { let (c, s) = (angle.cos(), angle.sin()); QDensity { x: self.x * c + self.z * s, y: self.y, z: -self.x * s + self.z * c } }
    fn dephase(&self, coherence: f64) -> Self { let k = coherence.clamp(0.0, 1.0); QDensity { x: self.x * k, y: self.y * k, z: self.z } }
}

#[derive(Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Booking {
    id: String, #[serde(default)] evidence_event_id: String, title: String, #[allow(dead_code)] station: String, channel_key: String,
    start: String, end: String, start_adjustment: i64, state: String,
    user_selected: bool, user_cancelled: bool,
    user_action_at: Option<String>, user_cancelled_at: Option<String>, observed_at: Option<String>,
    cancellation_context: String, recommendation_key: String, recommendation_created_at: Option<String>,
    #[allow(dead_code)] minimum_duration_suppressed: bool, #[allow(dead_code)] registration_origin: String,
    #[allow(dead_code)] import_source_key: String, #[allow(dead_code)] search_rule_id: String,
}
#[derive(Clone)]
struct TB { b: Booking, start: DateTime<FixedOffset>, end: DateTime<FixedOffset> }
fn parse(s: &str) -> DateTime<FixedOffset> { DateTime::parse_from_rfc3339(s).expect("timestamp") }
fn opt(s: &Option<String>) -> Option<DateTime<FixedOffset>> { s.as_deref().map(parse) }

impl TB {
    fn negative(&self) -> bool { (self.b.user_cancelled || self.b.state == "Cancelled") && self.b.cancellation_context != "stop-recording" }
    fn explicit(&self) -> bool { self.b.user_selected || self.b.registration_origin == "手動予約" || (!self.b.import_source_key.is_empty() && self.b.search_rule_id.is_empty() && self.b.recommendation_key.is_empty()) }
    fn positive(&self) -> bool { !self.b.user_cancelled && !self.b.minimum_duration_suppressed && !matches!(self.b.state.as_str(), "Cancelled" | "Disabled" | "Failed") }
    fn stamp(&self) -> Option<DateTime<FixedOffset>> { if self.negative() { opt(&self.b.user_cancelled_at) } else if self.explicit() { opt(&self.b.user_action_at) } else { None } }
    fn event_date(&self) -> DateTime<FixedOffset> {
        if let Some(s) = self.stamp() { return s; }
        if self.negative() { if let Some(o) = opt(&self.b.observed_at) { return o; } }
        if let Some(r) = opt(&self.b.recommendation_created_at) { return r; }
        self.start
    }
}
fn overlap(a: DateTime<FixedOffset>, b: DateTime<FixedOffset>, c: DateTime<FixedOffset>, d: DateTime<FixedOffset>) -> bool { a < d && b > c }

// ---- Series normalization (mirror of CognitionLearning.Series / Data.Norm) ----
fn timing_series(title: &str) -> String {
    let cuts = ['【', '「', '▽', '▼', '～', '〜', '—', '：'];
    let mut cut: i64 = title.char_indices().find(|(_, c)| cuts.contains(c)).map(|(i, _)| i as i64).unwrap_or(-1);
    if let Some(space) = title.find(' ') {
        let head = &title[..space];
        let has_kana = head.chars().any(|c| ('\u{3040}'..='\u{30ff}').contains(&c) || ('\u{4e00}'..='\u{9fff}').contains(&c));
        if space > 0 && has_kana && (cut < 0 || (space as i64) < cut) { cut = space as i64; }
    }
    let out = if cut > 0 { &title[..cut as usize] } else { title };
    out.trim().to_string()
}
fn series_text(title: &str) -> String {
    // remove [...] and ［...］ spans
    let mut text = String::new(); let mut depth: i32 = 0;
    for c in title.chars() {
        match c { '[' | '［' => depth += 1, ']' | '］' => depth = depth.saturating_sub(1), _ if depth == 0 => text.push(c), _ => {} }
    }
    // strip from the first 第N話/回 or #N to the end
    let chars: Vec<(usize, char)> = text.char_indices().collect();
    let mut cut: Option<usize> = None;
    for w in 0..chars.len() {
        let (i, c) = chars[w];
        if c == '第' || c == '#' || c == '＃' {
            let mut j = w + 1;
            if c == '第' {
                while j < chars.len() && chars[j].1.is_whitespace() { j += 1; }
                let digits = j;
                while j < chars.len() && chars[j].1.is_ascii_digit() { j += 1; }
                if j > digits {
                    while j < chars.len() && chars[j].1.is_whitespace() { j += 1; }
                    if j < chars.len() && (chars[j].1 == '話' || chars[j].1 == '回') { cut = Some(i); break; }
                }
            } else {
                while j < chars.len() && chars[j].1.is_whitespace() { j += 1; }
                if j < chars.len() && chars[j].1.is_ascii_digit() { cut = Some(i); break; }
            }
        }
    }
    if let Some(i) = cut { text.truncate(i); }
    timing_series(&text)
}
fn norm(s: &str) -> String {
    let cleaned: String = s.nfkc().collect();
    let mut collapsed = String::new(); let mut ws = false;
    for c in cleaned.chars() { if c.is_whitespace() { ws = true; } else { if ws && !collapsed.is_empty() { collapsed.push(' '); } ws = false; collapsed.push(c); } }
    let mut t = collapsed.trim().to_string();
    for tag in ["[再]", "[字]", "[デ]", "[解]", "[二]", "[多]", "[新]", "[終]", "[無料]"] { t = t.replace(tag, ""); }
    // C# removes [\s\p{P}\p{S}]; approximation: keep alphanumeric characters.
    let kept: String = t.chars().filter(|c| c.is_alphanumeric()).collect();
    kept.to_lowercase()
}
fn series(title: &str) -> String { norm(&series_text(title)) }

// ---- Engine ----
#[derive(Clone, Copy, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Options { enabled: bool, weight: f64, eta_scale: f64, half_life_days: f64, precession_days: f64, decoherence_half_life_days: f64, busy_rotation_radians: f64, rivalry_boost: f64 }
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Query { key: String, title: String, #[allow(dead_code)] station: String, start: String, end: String, classical_factor: f64 }
#[derive(Deserialize)]
struct Fixture { now: String, options: Options, history: Vec<Booking>, queries: Vec<Query> }

struct Engine { history: Vec<TB>, groups: HashMap<String, Vec<TB>>, now: DateTime<FixedOffset>, options: Options, states: HashMap<String, (QDensity, f64, i64, i64, i64)>, positives: Vec<usize> }
impl Engine {
    fn weight(&self, b: &TB) -> f64 {
        let days = ((self.now - b.event_date()).num_milliseconds() as f64 / 86400000.0).max(0.0);
        if days > 180.0 { 0.0 } else { 0.5f64.powf(days / self.options.half_life_days) }
    }
    // Positives are precomputed once; the scan early-exits on first overlap.
    fn competing(&self, b: &TB) -> bool { self.positives.iter().any(|&i| { let o = &self.history[i]; o.b.id != b.b.id && overlap(b.start, b.end, o.start, o.end) }) }
    fn state(&mut self, key: &str) -> (QDensity, f64, i64, i64, i64) {
        if let Some(v) = self.states.get(key) { return *v; }
        let relevant: Vec<TB> = self.groups.get(key).cloned().unwrap_or_default().into_iter().filter(|b| b.positive() || b.negative()).collect();
        let auto_sum: f64 = relevant.iter().filter(|b| b.positive() && !b.explicit()).map(|b| self.weight(b)*0.1).sum();
        let evidence_weight = |b: &TB| self.weight(b) * if b.negative() {1.5} else if b.explicit() {1.0} else {0.1*(0.25/auto_sum.max(1e-12)).min(1.0)};
        let (mut x, mut z, mut total, mut evidence) = (QDensity::prior().x * 4.0, QDensity::prior().z * 4.0, 4.0f64, 0.0f64);
        let (mut legacy, mut ordered, mut rival) = (0i64, 0i64, 0i64);
        let mut latest: Option<DateTime<FixedOffset>> = None;
        let touch = |b: &TB, latest: &mut Option<DateTime<FixedOffset>>| { if !b.negative() && !b.explicit() { return; } let d = b.event_date(); if latest.map_or(true, |l| d > l) { *latest = Some(d); } };
        for b in relevant.iter().filter(|b| b.stamp().is_none()) {
            let w = evidence_weight(b); if w <= 0.0 { continue; }
            touch(b, &mut latest);
            let context = b.negative() && self.competing(b);
            if context { x += w; evidence += 0.35 * w; rival += 1; } else { z += if b.positive() { w } else { -w }; evidence += w; }
            total += w; legacy += 1;
        }
        let mut state = QDensity { x: x / total, y: 0.0, z: z / total };
        let mut timed: Vec<&TB> = relevant.iter().filter(|b| b.stamp().map_or(false, |s| s <= self.now)).collect();
        timed.sort_by(|a, b| a.stamp().cmp(&b.stamp()).then(a.b.id.cmp(&b.b.id)));
        if timed.len() > 64 { timed.drain(..timed.len() - 64); }
        let mut previous: Option<DateTime<FixedOffset>> = None;
        for b in timed {
            let w = evidence_weight(b); if w <= 0.0 { continue; }
            touch(b, &mut latest);
            let stamp = b.stamp().unwrap();
            if let Some(p) = previous { state = state.precess(2.0 * std::f64::consts::PI * (stamp - p).num_milliseconds() as f64 / 86400000.0 / self.options.precession_days); }
            previous = Some(stamp);
            let context = b.negative() && self.competing(b);
            let eta = (if context { 0.12 } else if b.positive() { 0.12 } else { 0.20 }) * self.options.eta_scale * w;
            state = state.observe(if context { ALLOCATION } else { INTEREST }, if context || b.positive() { 1 } else { -1 }, eta);
            evidence += w * if context { 0.35 } else { 1.0 }; ordered += 1; if context { rival += 1; }
        }
        if let Some(l) = latest { let idle = ((self.now - l).num_milliseconds() as f64 / 86400000.0).max(0.0); state = state.dephase(0.5f64.powf(idle / self.options.decoherence_half_life_days)); }
        let value = (state, evidence, ordered, legacy, rival);
        self.states.insert(key.to_string(), value);
        value
    }
    fn evaluate(&mut self, q: &Query) -> serde_json::Value {
        let key = series(&q.title);
        let prior = self.state(&key);
        let (qs, qe) = (parse(&q.start), parse(&q.end));
        let busy = self.positives.iter().any(|&i| { let b = &self.history[i]; b.b.id != q.key && overlap(b.start, b.end, qs, qe) });
        let mut state = prior.0;
        let mut dephased = QDensity { x: 0.0, y: 0.0, z: state.z };
        if busy { state = state.rotate_y(self.options.busy_rotation_radians); dephased = dephased.rotate_y(self.options.busy_rotation_radians); }
        let probability = state.probability(INTEREST);
        let without = dephased.probability(INTEREST);
        let mut confidence = prior.1 / (prior.1 + 2.0);
        if prior.1 == 0.0 && busy { confidence = 0.2; }
        let mut quantum = (1.0 + confidence * (probability / 0.75 - 1.0)).clamp(0.45, 1.3);
        if busy && prior.4 > 0 && quantum < 1.0 { quantum = (1.0 + (quantum - 1.0) * (1.0 + self.options.rivalry_boost * prior.4.min(3) as f64)).clamp(0.45, 1.3); }
        let factor = if self.options.enabled { (self.options.weight * quantum + (1.0 - self.options.weight) * q.classical_factor).clamp(0.45, 1.3) } else { q.classical_factor };
        serde_json::json!({"key": q.key, "probability": probability, "dephasedProbability": without, "quantumFactor": quantum, "factor": factor, "orderedEvents": prior.2, "legacyEvents": prior.3, "busy": busy})
    }
}

fn build_engine(bookings: &[Booking], now: DateTime<FixedOffset>, options: Options) -> Engine {
    // Dedupe like the C# engine: group by (channel, adjusted start), last positive wins, else last.
    let mut order: Vec<(String, i64)> = Vec::new();
    let mut slots: HashMap<(String, i64), (Option<TB>, TB)> = HashMap::new();
    for b in bookings {
        let tb = TB { b: b.clone(), start: parse(&b.start), end: parse(&b.end) };
        let key = (format!("{}|{}", b.channel_key, b.evidence_event_id), tb.start.timestamp_nanos_opt().unwrap() - b.start_adjustment as i64 * 1_000_000_000);
        let entry = slots.entry(key.clone()).or_insert_with(|| { order.push(key.clone()); (None, tb.clone()) });
        if tb.positive() && (tb.explicit() || entry.0.as_ref().map_or(true, |old| !old.explicit())) { entry.0 = Some(tb.clone()); }
        entry.1 = tb;
    }
    let history: Vec<TB> = order.iter().map(|k| { let (p, l) = &slots[k]; p.clone().unwrap_or_else(|| l.clone()) }).collect();
    let mut groups: HashMap<String, Vec<TB>> = HashMap::new();
    for b in &history { groups.entry(series(&b.b.title)).or_default().push(b.clone()); }
    let positives: Vec<usize> = history.iter().enumerate().filter(|(_, b)| b.positive() && b.explicit()).map(|(i, _)| i).collect();
    Engine { history, groups, now, options, states: HashMap::new(), positives }
}

// ---- D: QuantumCalibrator port (leave-one-out log-loss grid search) ----
#[derive(Clone, Copy, Serialize)]
#[serde(rename_all = "PascalCase")]
struct Calibration { eta_scale: f64, half_life_days: f64, log_loss: f64, samples: i64,
    #[serde(default = "default_precession")] precession_days: f64,
    #[serde(default = "default_decoherence")] decoherence_half_life_days: f64 }

// Mirrors QuantumCalibrator.ExtractEvents: timed positive/negative events
// up to now, oldest first, capped at the latest 120.
fn extract_events<'a>(bookings: &'a [Booking], now: DateTime<FixedOffset>) -> Vec<&'a Booking> {
    let mut events: Vec<&Booking> = bookings.iter().filter(|b| {
        let tb = TB { b: (*b).clone(), start: parse(&b.start), end: parse(&b.end) };
        ((tb.positive() && tb.explicit()) || tb.negative()) && tb.stamp().map_or(false, |s| s <= now)
    }).collect();
    events.sort_by(|a, b| {
        let ta = TB { b: (*a).clone(), start: parse(&a.start), end: parse(&a.end) };
        let tb = TB { b: (*b).clone(), start: parse(&b.start), end: parse(&b.end) };
        ta.stamp().cmp(&tb.stamp()).then(a.id.cmp(&b.id))
    });
    if events.len() > 120 { events.drain(..events.len() - 120); }
    events
}

// Mirrors QuantumCalibrator.MeanLogLoss over a fixed option set.
// Events are independent leave-one-out problems: they are evaluated in
// parallel across threads, but the per-event losses are summed
// sequentially in event order, so the result is bit-identical.
fn event_loss(bookings: &[Booking], e: &Booking, options: Options) -> f64 {
    let tb_e = TB { b: e.clone(), start: parse(&e.start), end: parse(&e.end) };
    let stamp = tb_e.stamp().unwrap();
    let rest: Vec<Booking> = bookings.iter().filter(|b| {let t=TB{b:(*b).clone(),start:parse(&b.start),end:parse(&b.end)};b.id != e.id && t.stamp().map_or(true,|s|s<stamp)}).cloned().collect();
    let mut engine = build_engine(&rest, stamp, options);
    let state = engine.state(&series(&e.title));
    let context = tb_e.negative() && engine.competing(&tb_e);
    let p = state.0.probability(if context { ALLOCATION } else { INTEREST });
    let observed = if context || tb_e.positive() { p } else { 1.0 - p };
    -observed.clamp(0.02, 0.98).ln()
}
fn mean_log_loss(bookings: &[Booking], events: &[&Booking], options: Options) -> f64 {
    let n = events.len();
    let mut losses = vec![0.0f64; n];
    let threads = std::thread::available_parallelism().map(|v| v.get()).unwrap_or(1).min(n.max(1));
    if threads <= 1 {
        for (i, e) in events.iter().enumerate() { losses[i] = event_loss(bookings, e, options); }
    } else {
        let chunk = (n + threads - 1) / threads;
        std::thread::scope(|s| {
            for (ci, part) in losses.chunks_mut(chunk).enumerate() {
                let base = ci * chunk;
                s.spawn(move || {
                    for (j, slot) in part.iter_mut().enumerate() { *slot = event_loss(bookings, events[base + j], options); }
                });
            }
        });
    }
    losses.iter().sum::<f64>() / n as f64
}

fn calibrate(bookings: &[Booking], now: DateTime<FixedOffset>, baseline: &Options) -> Option<Calibration> {
    let events = extract_events(bookings, now);
    if events.len() < 8 { return None; }
    let mut best: Option<Calibration> = None;
    for eta in [0.7f64, 1.0, 1.4] { for half in [30f64, 45.0, 70.0] {
        let options = Options { enabled: true, weight: baseline.weight, eta_scale: eta, half_life_days: half,
            precession_days: baseline.precession_days, decoherence_half_life_days: baseline.decoherence_half_life_days,
            busy_rotation_radians: baseline.busy_rotation_radians, rivalry_boost: baseline.rivalry_boost };
        let mean = mean_log_loss(bookings, &events, options);
        if best.map_or(true, |b| mean < b.log_loss) { best = Some(Calibration { eta_scale: eta, half_life_days: half, log_loss: mean, samples: events.len() as i64, precession_days: 21.0, decoherence_half_life_days: 60.0 }); }
    } }
    best
}

// Mirrors QuantumCalibrator.CalibrateChaos: a deterministic logistic map
// (r=3.99, seed derived from the history) explores 24 candidate option
// sets over EtaScale / HalfLifeDays / PrecessionDays /
// DecoherenceHalfLifeDays; the lowest leave-one-out log-loss wins.
// Adoption stays guarded on the C# side (ChaosComponent).
fn utc_ticks(start: &str) -> i64 {
    // .NET DateTimeOffset.UtcTicks: 100ns units since 0001-01-01.
    parse(start).timestamp_nanos_opt().unwrap() / 100 + 621_355_968_000_000_000
}
fn calibrate_chaos(bookings: &[Booking], now: DateTime<FixedOffset>, baseline: &Options) -> Option<Calibration> {
    let events = extract_events(bookings, now);
    if events.len() < 8 { return None; }
    let tick_sum: i64 = events.iter().map(|e| utc_ticks(&e.start) % 997).sum();
    let mut x = ((events.len() as f64 * 0.013 + tick_sum as f64 * 0.000001) % 0.9) + 0.05;
    let mut best: Option<Calibration> = None;
    for _ in 0..24 {
        x = 3.99 * x * (1.0 - x); let eta = 0.55 + 1.2 * x;
        x = 3.99 * x * (1.0 - x); let half = 14.0 + 106.0 * x;
        x = 3.99 * x * (1.0 - x); let precession = 5.0 + 85.0 * x;
        x = 3.99 * x * (1.0 - x); let decoherence = 14.0 + 166.0 * x;
        let options = Options { enabled: true, weight: baseline.weight, eta_scale: eta, half_life_days: half,
            precession_days: precession, decoherence_half_life_days: decoherence,
            busy_rotation_radians: baseline.busy_rotation_radians, rivalry_boost: baseline.rivalry_boost };
        let loss = mean_log_loss(bookings, &events, options);
        if best.map_or(true, |b| loss < b.log_loss) { best = Some(Calibration { eta_scale: eta, half_life_days: half, log_loss: loss, samples: events.len() as i64, precession_days: precession, decoherence_half_life_days: decoherence }); }
    }
    best
}

// ---- QuantumCognitionOptions file I/O port (quantum-options.json) ----
// Mirrors the C# Load/Save: PascalCase JSON, Weight validated by error,
// every other parameter clamped to its range (non-finite -> default).
#[derive(Clone, Copy, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", default)]
struct OptionsFile { enabled: bool, weight: f64, eta_scale: f64, half_life_days: f64, precession_days: f64, decoherence_half_life_days: f64, busy_rotation_radians: f64, rivalry_boost: f64 }
impl Default for OptionsFile {
    fn default() -> Self { OptionsFile { enabled: true, weight: 0.70, eta_scale: 1.0, half_life_days: 45.0, precession_days: 21.0, decoherence_half_life_days: 60.0, busy_rotation_radians: 0.30, rivalry_boost: 0.15 } }
}
impl OptionsFile {
    fn engine(&self) -> Options { Options { enabled: self.enabled, weight: self.weight, eta_scale: self.eta_scale, half_life_days: self.half_life_days, precession_days: self.precession_days, decoherence_half_life_days: self.decoherence_half_life_days, busy_rotation_radians: self.busy_rotation_radians, rivalry_boost: self.rivalry_boost } }
    fn validate_weight(&self, message: &str) -> Result<(), String> { if !self.weight.is_finite() || !(0.0..=1.0).contains(&self.weight) { return Err(message.to_string()); } Ok(()) }
    fn clamped(mut self) -> Self {
        let cl = |v: f64, lo: f64, hi: f64, d: f64| if v.is_finite() { v.clamp(lo, hi) } else { d };
        self.eta_scale = cl(self.eta_scale, 0.5, 2.0, 1.0);
        self.half_life_days = cl(self.half_life_days, 7.0, 180.0, 45.0);
        self.precession_days = cl(self.precession_days, 3.0, 180.0, 21.0);
        self.decoherence_half_life_days = cl(self.decoherence_half_life_days, 7.0, 365.0, 60.0);
        self.busy_rotation_radians = cl(self.busy_rotation_radians, 0.0, 1.0, 0.30);
        self.rivalry_boost = cl(self.rivalry_boost, 0.0, 0.5, 0.15);
        self
    }
}
fn options_path(home: &str) -> std::path::PathBuf { Path::new(home).join("quantum-options.json") }
fn load_options(home: &str) -> Result<OptionsFile, String> {
    let path = options_path(home);
    // Same recovery rules as every durable JSON file: a missing or
    // corrupt body is restored from .bak first, and an unrecoverable
    // state is an error here too instead of silently serving defaults.
    let _guard = durable_gate().lock().unwrap_or_else(|p| p.into_inner());
    durable_recover(&path)?;
    drop(_guard);
    let parsed: OptionsFile = match std::fs::read_to_string(&path) {
        Ok(text) => { let t = text.trim(); if t == "null" { OptionsFile::default() } else { serde_json::from_str(&text).map_err(|e| e.to_string())? } }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => OptionsFile::default(),
        Err(e) => return Err(e.to_string()),
    };
    parsed.validate_weight("量子認知の反映率は0〜100%で指定してください。")?;
    Ok(parsed.clamped())
}
fn save_options(home: &str, options: &OptionsFile) -> Result<(), String> {
    options.validate_weight("量子認知の反映率を確認してください。")?;
    let text = serde_json::to_string(options).map_err(|e| e.to_string())?;
    durable_write_json(&options_path(home).to_string_lossy(), &text)
}

// ---- Scheduler allocation port (stage 2 of the .NET removal) ----
// Line-for-line ports of IndependentScheduler.CanAllocate,
// CanPreserveUserSlots and PlannedDrivers (ZooStudio), so allocation
// decisions can be dual-run against the C# implementation on identical
// input before the default moves. All times are UTC nanoseconds; the
// preparation window and the +2s tail mirror
// IndependentScheduler.Overlap exactly.
const NS: i64 = 1_000_000_000;

#[derive(Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
struct STuner { driver: String, #[serde(default)] channels: Vec<String> }
#[derive(Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
struct SBooking { id: String, channel: String, start: String, end: String, state: String, #[serde(default)] driver: String, #[serde(default)] preferred: String }
#[derive(Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
struct SAdded { channel: String, start: String, end: String, #[serde(default)] fixed: String }

fn eq_oic(a: &str, b: &str) -> bool {
    // StringComparison.OrdinalIgnoreCase: per-char invariant uppercase.
    let mut ia = a.chars(); let mut ib = b.chars();
    loop {
        match (ia.next(), ib.next()) {
            (None, None) => return true,
            (Some(x), Some(y)) => {
                if x.to_uppercase().collect::<String>() != y.to_uppercase().collect::<String>() { return false; }
            }
            _ => return false,
        }
    }
}
fn ts(s: &str) -> i64 { parse(s).timestamp_nanos_opt().unwrap() }
fn sched_overlap(prep: i64, a: i64, b: i64, c: i64, d: i64) -> bool { a - prep * NS < d + 2 * NS && c - prep * NS < b + 2 * NS }
fn booking_active(state: &str) -> bool { matches!(state, "Starting" | "Preparing" | "Recording" | "Checking" | "Stopping") }
fn booking_pending(state: &str) -> bool { state == "Queued" || booking_active(state) }
fn distinct_tuners(tuners: &[STuner]) -> Vec<STuner> {
    let mut out: Vec<STuner> = Vec::new();
    for t in tuners { if !out.iter().any(|o| eq_oic(&o.driver, &t.driver)) { out.push(t.clone()); } }
    out
}
struct STask { start: i64, end: i64 }
fn sweep_exceeds(tasks: &[STask], prep: i64, limit: i64) -> bool {
    let mut edges: Vec<(i64, i64)> = Vec::with_capacity(tasks.len() * 2);
    for t in tasks { edges.push((t.start - prep * NS, 1)); edges.push((t.end + 2 * NS, -1)); }
    edges.sort_by(|x, y| x.0.cmp(&y.0).then(x.1.cmp(&y.1)));
    let mut concurrent = 0i64;
    for e in &edges { concurrent += e.1; if concurrent > limit { return true; } }
    false
}
fn alloc_assign(n: usize, tasks: &[(String, i64, i64, String)], tuners: &[STuner], prep: i64, assigned: &mut Vec<(usize, i64, i64)>) -> bool {
    if n == tasks.len() { return true; }
    let task = &tasks[n];
    for i in 0..tuners.len() {
        if !task.3.is_empty() && !eq_oic(&task.3, &tuners[i].driver) { continue; }
        if !tuners[i].channels.iter().any(|c| c == &task.0) { continue; }
        if assigned.iter().any(|a| a.0 == i && sched_overlap(prep, task.1, task.2, a.1, a.2)) { continue; }
        assigned.push((i, task.1, task.2));
        if alloc_assign(n + 1, tasks, tuners, prep, assigned) { return true; }
        assigned.pop();
    }
    false
}
fn can_allocate(tuners_in: &[STuner], existing: &[SBooking], added: &SAdded, prep: i64) -> bool {
    let (a_start, a_end) = (ts(&added.start), ts(&added.end));
    let mut tasks: Vec<(String, i64, i64, String)> = Vec::new();
    for b in existing {
        let (bs, be) = (ts(&b.start), ts(&b.end));
        if sched_overlap(prep, a_start, a_end, bs, be) {
            tasks.push((b.channel.clone(), bs, be, if booking_active(&b.state) { b.driver.clone() } else { b.preferred.clone() }));
        }
    }
    tasks.push((added.channel.clone(), a_start, a_end, added.fixed.clone()));
    let tuners = distinct_tuners(tuners_in);
    let sweep: Vec<STask> = tasks.iter().map(|t| STask { start: t.1, end: t.2 }).collect();
    if sweep_exceeds(&sweep, prep, tuners.len() as i64) { return false; }
    alloc_assign(0, &tasks, &tuners, prep, &mut Vec::new())
}
fn can_preserve(tuners_in: &[STuner], bookings: &[SBooking], start_s: &str, end_s: &str, prep: i64, reserve: i64) -> bool {
    let mut drivers: Vec<&str> = Vec::new();
    for t in tuners_in { if !drivers.iter().any(|d| eq_oic(d, &t.driver)) { drivers.push(&t.driver); } }
    let tc = drivers.len() as i64;
    let kept = reserve.clamp(0, (tc - 1).max(0));
    if kept == 0 || tc <= 1 { return true; }
    let (start, end) = (ts(start_s), ts(end_s));
    let mut tasks: Vec<STask> = Vec::new();
    for b in bookings {
        if !booking_pending(&b.state) { continue; }
        let (bs, be) = (ts(&b.start), ts(&b.end));
        if sched_overlap(prep, start, end, bs, be) { tasks.push(STask { start: bs, end: be }); }
    }
    tasks.push(STask { start, end });
    !sweep_exceeds(&tasks, prep, tc - kept)
}
struct PBooking { id: String, channel: String, start: i64, end: i64, state: String, driver: String, preferred: String }
fn oic_get(map: &[(String, i64)], key: &str) -> Option<i64> { map.iter().find(|(k, _)| eq_oic(k, key)).map(|e| e.1) }
fn oic_add(map: &mut Vec<(String, i64)>, key: &str, delta: i64) {
    match map.iter_mut().find(|(k, _)| eq_oic(k, key)) { Some(e) => e.1 += delta, None => map.push((key.to_string(), delta)) }
}
fn oic_set_max(map: &mut Vec<(String, i64)>, key: &str, value: i64) {
    match map.iter_mut().find(|(k, _)| eq_oic(k, key)) { Some(e) => { if value > e.1 { e.1 = value; } }, None => map.push((key.to_string(), value)) }
}
fn oic_set(map: &mut Vec<(String, i64)>, key: &str, value: i64) {
    match map.iter_mut().find(|(k, _)| eq_oic(k, key)) { Some(e) => e.1 = value, None => map.push((key.to_string(), value)) }
}
fn planned_drivers(tuners_in: &[STuner], bookings_in: &[SBooking], prep: i64) -> Vec<(String, String)> {
    let tuners = distinct_tuners(tuners_in);
    let bookings: Vec<PBooking> = bookings_in.iter().map(|b| PBooking { id: b.id.clone(), channel: b.channel.clone(), start: ts(&b.start), end: ts(&b.end), state: b.state.clone(), driver: b.driver.clone(), preferred: b.preferred.clone() }).collect();
    let mut usage: Vec<(String, i64)> = Vec::new();
    let mut last_use: Vec<(String, i64)> = Vec::new();
    for b in &bookings {
        if booking_pending(&b.state) || b.driver.is_empty() { continue; }
        oic_add(&mut usage, &b.driver, 1);
        oic_set_max(&mut last_use, &b.driver, b.start);
    }
    let mut pending: Vec<&PBooking> = bookings.iter().filter(|b| booking_pending(&b.state)).collect();
    pending.sort_by(|a, b| a.start.cmp(&b.start).then_with(|| a.id.cmp(&b.id)));
    let mut result: Vec<(String, String)> = Vec::new();
    let mut begin = 0usize;
    while begin < pending.len() {
        let mut end = begin + 1;
        let mut until = pending[begin].end + 2 * NS;
        while end < pending.len() && pending[end].start - prep * NS < until {
            if pending[end].end + 2 * NS > until { until = pending[end].end + 2 * NS; }
            end += 1;
        }
        let group: Vec<&PBooking> = pending[begin..end].to_vec();
        begin = end;
        let options: Vec<Vec<usize>> = group.iter().map(|b| {
            tuners.iter().enumerate().filter(|(_, t)| {
                t.channels.iter().any(|c| c == &b.channel)
                    && if booking_active(&b.state) { eq_oic(&t.driver, &b.driver) } else { b.preferred.is_empty() || eq_oic(&t.driver, &b.preferred) }
            }).map(|(i, _)| i).collect()
        }).collect();
        let mut order: Vec<usize> = (0..group.len()).collect();
        order.sort_by(|&x, &y| options[x].len().cmp(&options[y].len()).then(group[x].start.cmp(&group[y].start)).then_with(|| group[x].id.cmp(&group[y].id)));
        let mut chosen: Vec<(String, String)> = Vec::new();
        let mut steps: i64 = 0;
        if plan_assign(0, &group, &order, &options, &tuners, &usage, &last_use, prep, &mut chosen, &mut steps) {
            for (id, driver) in &chosen {
                result.push((id.clone(), driver.clone()));
                oic_add(&mut usage, driver, 1);
                let start = group.iter().find(|b| &b.id == id).unwrap().start;
                oic_set(&mut last_use, driver, start);
            }
        }
    }
    result
}
fn tuner_number(driver: &str) -> i64 {
    // Mirrors the C# TunerNumber: BonDriver_PX*_D<n>.dll -> n, else -1.
    // Automatic assignment priority is higher numbers first (D4 -> D0).
    let name = driver.rsplit(['\\', '/']).next().unwrap_or(driver).to_lowercase();
    if !name.starts_with("bondriver_px") || !name.ends_with(".dll") { return -1; }
    let Some(pos) = name.rfind("_d") else { return -1; };
    let digits: String = name[pos + 2..].chars().take_while(|c| c.is_ascii_digit()).collect();
    if digits.is_empty() || &name[pos + 2 + digits.len()..] != ".dll" { return -1; }
    digits.parse().unwrap_or(-1)
}
#[allow(clippy::too_many_arguments)]
fn plan_assign(n: usize, group: &[&PBooking], order: &[usize], options: &[Vec<usize>], tuners: &[STuner], usage: &[(String, i64)], last_use: &[(String, i64)], prep: i64, chosen: &mut Vec<(String, String)>, steps: &mut i64) -> bool {
    if n == order.len() { return true; }
    *steps += 1;
    if *steps > 100000 { return false; }
    let booking = group[order[n]];
    let mut candidates: Vec<usize> = options[order[n]].clone();
    candidates.sort_by(|&x, &y| {
        let dx = &tuners[x].driver; let dy = &tuners[y].driver;
        let kx = oic_get(usage, dx).unwrap_or(0) + chosen.iter().filter(|(_, d)| eq_oic(d, dx)).count() as i64;
        let ky = oic_get(usage, dy).unwrap_or(0) + chosen.iter().filter(|(_, d)| eq_oic(d, dy)).count() as i64;
        tuner_number(dy).cmp(&tuner_number(dx)).then(kx.cmp(&ky)).then(oic_get(last_use, dx).unwrap_or(i64::MIN).cmp(&oic_get(last_use, dy).unwrap_or(i64::MIN)))
    });
    for ti in candidates {
        let driver = &tuners[ti].driver;
        let clash = chosen.iter().any(|(oid, od)| {
            eq_oic(od, driver) && {
                let other = group.iter().find(|b| &b.id == oid).unwrap();
                sched_overlap(prep, booking.start, booking.end, other.start, other.end)
            }
        });
        if clash { continue; }
        chosen.push((booking.id.clone(), driver.clone()));
        if plan_assign(n + 1, group, order, options, tuners, usage, last_use, prep, chosen, steps) { return true; }
        chosen.pop();
    }
    false
}

// ---- Distribution allocation (Hermes 0.1.19, compare stage) ----
// Same grouping/backtracking skeleton as planned_drivers, but the
// candidate order comes from a distribution score instead of the
// fixed higher-tuner-number-first priority: a tuner's score falls
// as its recorded usage, recorded minutes and failures grow, rises
// the longer it has rested, and carries a small deterministic
// per-booking spread (hash of booking id + driver) so near-equal
// tuners do not line up on the same choice every time. The scoring
// is a pure function of the inputs, so compare runs are stable.
#[derive(Clone)]
struct DStats { usage: i64, minutes: i64, failures: i64, last_use: i64 }
fn dist_spread(id: &str, driver: &str) -> f64 {
    // FNV-1a over "id|driver", mapped to [0, 5).
    let mut h: u64 = 0xcbf29ce484222325;
    for b in id.bytes().chain(std::iter::once(b'|')).chain(driver.bytes()) {
        h ^= b as u64;
        h = h.wrapping_mul(0x100000001b3);
    }
    (h % 1000) as f64 / 200.0
}
fn dist_score(booking: &PBooking, driver: &str, stats: &[(String, DStats)], chosen: &[(String, String)]) -> f64 {
    let st = stats.iter().find(|(k, _)| eq_oic(k, driver)).map(|(_, s)| s);
    let usage = st.map(|s| s.usage).unwrap_or(0) + chosen.iter().filter(|(_, d)| eq_oic(d, driver)).count() as i64;
    let minutes = st.map(|s| s.minutes).unwrap_or(0);
    let failures = st.map(|s| s.failures).unwrap_or(0);
    let last = st.map(|s| s.last_use).unwrap_or(i64::MIN);
    let rest = if last == i64::MIN { 4.0 } else { ((booking.start - last) as f64 / 3_600_000_000_000.0).clamp(0.0, 48.0) / 48.0 * 4.0 };
    100.0
        - 12.0 * (1.0 + usage as f64).ln()
        - (minutes as f64 / 120.0).min(25.0)
        - 30.0 * failures as f64
        + rest
        + dist_spread(&booking.id, driver)
}
fn planned_drivers_dist(tuners_in: &[STuner], bookings_in: &[SBooking], prep: i64) -> (Vec<(String, String)>, Vec<(String, DStats)>) {
    let tuners = distinct_tuners(tuners_in);
    let bookings: Vec<PBooking> = bookings_in.iter().map(|b| PBooking { id: b.id.clone(), channel: b.channel.clone(), start: ts(&b.start), end: ts(&b.end), state: b.state.clone(), driver: b.driver.clone(), preferred: b.preferred.clone() }).collect();
    let mut stats: Vec<(String, DStats)> = Vec::new();
    for b in &bookings {
        if booking_pending(&b.state) || b.driver.is_empty() { continue; }
        let entry = match stats.iter_mut().find(|(k, _)| eq_oic(k, &b.driver)) {
            Some(e) => &mut e.1,
            None => { stats.push((b.driver.clone(), DStats { usage: 0, minutes: 0, failures: 0, last_use: i64::MIN })); &mut stats.last_mut().unwrap().1 }
        };
        entry.usage += 1;
        entry.minutes += (b.end - b.start) / NS / 60;
        if b.state == "Failed" { entry.failures += 1; }
        if b.start > entry.last_use { entry.last_use = b.start; }
    }
    let snapshot = stats.clone();
    let mut pending: Vec<&PBooking> = bookings.iter().filter(|b| booking_pending(&b.state)).collect();
    pending.sort_by(|a, b| a.start.cmp(&b.start).then_with(|| a.id.cmp(&b.id)));
    let mut result: Vec<(String, String)> = Vec::new();
    let mut begin = 0usize;
    while begin < pending.len() {
        let mut end = begin + 1;
        let mut until = pending[begin].end + 2 * NS;
        while end < pending.len() && pending[end].start - prep * NS < until {
            if pending[end].end + 2 * NS > until { until = pending[end].end + 2 * NS; }
            end += 1;
        }
        let group: Vec<&PBooking> = pending[begin..end].to_vec();
        begin = end;
        let options: Vec<Vec<usize>> = group.iter().map(|b| {
            tuners.iter().enumerate().filter(|(_, t)| {
                t.channels.iter().any(|c| c == &b.channel)
                    && if booking_active(&b.state) { eq_oic(&t.driver, &b.driver) } else { b.preferred.is_empty() || eq_oic(&t.driver, &b.preferred) }
            }).map(|(i, _)| i).collect()
        }).collect();
        let mut order: Vec<usize> = (0..group.len()).collect();
        order.sort_by(|&x, &y| options[x].len().cmp(&options[y].len()).then(group[x].start.cmp(&group[y].start)).then_with(|| group[x].id.cmp(&group[y].id)));
        let mut chosen: Vec<(String, String)> = Vec::new();
        let mut steps: i64 = 0;
        if plan_assign_dist(0, &group, &order, &options, &tuners, &stats, prep, &mut chosen, &mut steps) {
            for (id, driver) in &chosen {
                result.push((id.clone(), driver.clone()));
                let booking = group.iter().find(|b| &b.id == id).unwrap();
                if let Some(e) = stats.iter_mut().find(|(k, _)| eq_oic(k, driver)) {
                    e.1.usage += 1;
                    e.1.minutes += (booking.end - booking.start) / NS / 60;
                    e.1.last_use = booking.start;
                }
            }
        }
    }
    (result, snapshot)
}
#[allow(clippy::too_many_arguments)]
fn plan_assign_dist(n: usize, group: &[&PBooking], order: &[usize], options: &[Vec<usize>], tuners: &[STuner], stats: &[(String, DStats)], prep: i64, chosen: &mut Vec<(String, String)>, steps: &mut i64) -> bool {
    if n == order.len() { return true; }
    *steps += 1;
    if *steps > 100000 { return false; }
    let booking = group[order[n]];
    let mut candidates: Vec<usize> = options[order[n]].clone();
    candidates.sort_by(|&x, &y| {
        let dx = &tuners[x].driver; let dy = &tuners[y].driver;
        let sx = dist_score(booking, dx, stats, chosen);
        let sy = dist_score(booking, dy, stats, chosen);
        sy.total_cmp(&sx).then(tuner_number(dx).cmp(&tuner_number(dy))).then_with(|| dx.cmp(dy))
    });
    for ti in candidates {
        let driver = &tuners[ti].driver;
        let clash = chosen.iter().any(|(oid, od)| {
            eq_oic(od, driver) && {
                let other = group.iter().find(|b| &b.id == oid).unwrap();
                sched_overlap(prep, booking.start, booking.end, other.start, other.end)
            }
        });
        if clash { continue; }
        chosen.push((booking.id.clone(), driver.clone()));
        if plan_assign_dist(n + 1, group, order, options, tuners, stats, prep, chosen, steps) { return true; }
        chosen.pop();
    }
    false
}

// ---- Scan (stage 2b): SearchRuleMatches port ----
// Mirrors ZooStudioBackend.SearchRuleMatches and its helpers
// (StudioKeywordPolicy.Effective, KeywordMatchEvidence, KeywordRuleOptions,
// ReservationImport.SameStation, Data.Clean / Data.StationKey) so the C#
// keyword scan can shadow every rule/show pair in compare mode. Genre is
// not a Studio search condition (KeywordEpgPolicy.GenreMatches is a
// constant true), so the ignoreGenre request flag is accepted and not
// consulted. Known dialect surface, to be washed out by compare on real
// data:.NET Regex is a backtracking engine (backreferences / lookahead
// fail to compile here and surface as a rule error),.NET applies a 50 ms
// match timeout (the Rust engine is linear-time, so none is needed), and
// OrdinalIgnoreCase folds per char via invariant uppercase on both sides.

#[derive(Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ScanRule {
id: String,
#[serde(default = "default_true")] enabled: bool,
#[serde(default)] title: String,
#[serde(default)] detail: String,
#[serde(default)] stations: String,
#[serde(default)] days: String,
#[serde(default)] fields: HashMap<String, String>,
}
fn default_true() -> bool { true}

#[derive(Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ScanShow {
key: String,
service_id: i64,
#[serde(default)] station: String,
#[serde(default)] title: String,
#[serde(default)] description: String,
start: String,
end: String,
}
struct ScanShowP {
key: String, service_id: i64, station: String, title: String, description: String,
start: DateTime<FixedOffset>, end: DateTime<FixedOffset>,
}

fn scan_clean(s: &str) -> String {
// Data.Clean: Normalize(FormKC), Regex.Replace(@"\s+", " "), Trim.
let mut out = String::new();
let mut pending_space = false;
for c in s.nfkc() {
if c.is_whitespace() { pending_space = true;}
else {
if pending_space &&!out.is_empty() { out.push(' ');}
pending_space = false;
out.push(c);
}
}
out
}
fn oic_fold(s: &str) -> String { s.chars().flat_map(|c| c.to_uppercase()).collect()}
fn contains_oic(haystack: &str, needle: &str) -> bool {
if needle.is_empty() { return true;}
oic_fold(haystack).contains(&oic_fold(needle))
}
fn scan_compact(s: &str) -> String { scan_clean(s).replace(' ', "").replace('\u{3000}', "")}
fn normalize_ng(s: &str) -> String { scan_clean(s).chars().filter(|c|!c.is_whitespace()).collect()}

fn effective_fields(raw: &HashMap<String, String>) -> HashMap<String, String> {
// StudioKeywordPolicy.Effective: only the editor-visible keys survive
// (plus STATION<digits>), then the search version and the time-window
// switch are forced on.
const VISIBLE: &[&str] = &["SEARCHID","VALIDATE","TWORD","DWORD","MATCHOR","STUDIOREGEX","STUDIOSEARCHVERSION","STUDIOIGNORESPACES","STUDIONGJSON","STUDIONG","WEEK","VALIDST","STUDIOSTARTMINUTE","STUDIOWINDOWMINUTES","STHOUR","DRHOUR","REDAY","TALE","STUDIOMINPROGRAMSECONDS","BC25","STUDIOSTATIONKEYS","STUDIOBGCOLOR"];
let mut out: HashMap<String, String> = HashMap::new();
for (k, v) in raw {
let station_key = k.strip_prefix("STATION").map(|rest| rest.chars().all(|c| c.is_ascii_digit())).unwrap_or(false);
if VISIBLE.contains(&k.as_str()) || station_key { out.insert(k.clone(), v.clone());}
}
out.insert("STUDIOSEARCHVERSION".to_string(), "1".to_string());
out.insert("VALIDST".to_string(), "1".to_string());
out
}
fn fget<'a>(fields: &'a HashMap<String, String>, key: &str) -> Option<&'a str> { fields.get(key).map(|v| v.as_str())}
fn legacy_exact(fields: &HashMap<String, String>) -> bool { fget(fields, "FUZZY") == Some("0") && fget(fields, "STUDIOSEARCHVERSION")!= Some("1")}
fn parse_dotnet_int(s: &str) -> Option<i64> {
// int.TryParse with the default number style: surrounding whitespace
// and a leading sign are allowed; the value must fit an Int32.
let t = s.trim();
if t.is_empty() { return None;}
t.parse::<i64>().ok().filter(|v| *v >= i32::MIN as i64 && *v <= i32::MAX as i64)
}

fn blocks_length(fields: &HashMap<String, String>, show: &ScanShowP) -> Result<bool, String> {
let Some(raw) = fields.get("STUDIOMINPROGRAMSECONDS") else { return Ok(false)};
let limit = parse_dotnet_int(raw).filter(|v| *v >= 0 && *v <= 599999)
.ok_or_else(|| "番組の長さの設定を確認してください。".to_string())?;
Ok(limit > 0 && (show.end - show.start).num_seconds() <= limit)
}

fn is_rerun_title(title: &str) -> bool {
// BC25 rerun marker on the FormKC title: [再] / (bracket variants)
// or the squared "re" symbol U+1F21E.
let t: String = title.nfkc().collect();
if t.contains('\u{1F21E}') { return true;}
let chars: Vec<char> = t.chars().collect();
for w in chars.windows(3) {
if matches!(w[0], '[' | '\u{FF3B}' | '\u{3010}') && w[1] == '再' && matches!(w[2], ']' | '\u{FF3D}' | '\u{3011}') { return true;}
}
false
}

fn station_key_of(text: &str) -> String {
// Data.StationKey on the space-stripped cleaned text.
let key: String = scan_clean(text).chars().filter(|c| *c!= ' ').collect();
match key.as_str() {
"テレビ朝日" | "テレ朝" => "テレビ朝日".to_string(),
"NHKEテレ" | "Eテレ" => "Eテレ".to_string(),
"日本テレビ" | "日テレ" => "日本テレビ".to_string(),
"テレビ東京" | "テレ東" => "テレビ東京".to_string(),
"フジテレビ" | "フジ" => "フジテレビ".to_string(),
"TOKYOMX1" | "TOKYOMX" | "MX1" | "MX" => "TOKYOMX".to_string(),
_ => key,
}
}
fn prefixed_bracket(t: &str, prefix: &str) -> bool {
// ^prefix(?:[1-3]|・|$) on the space-stripped text.
if!t.starts_with(prefix) { return false;}
let rest = &t[prefix.len()..];
rest.is_empty() || rest.starts_with(['1', '2', '3', '・'])
}
fn station_normalize(text: &str) -> String {
// ReservationImport.SameStation's Normalize.
let t: String = scan_clean(text).chars().filter(|c| *c!= ' ').collect();
if t == "NHK" || prefixed_bracket(&t, "NHK総合") { return "NHK総合".to_string();}
if prefixed_bracket(&t, "NHKEテレ") || prefixed_bracket(&t, "NHK教育") { return "Eテレ".to_string();}
const MAJORS: &[&str] = &["TBS","日テレ","日本テレビ","テレビ朝日","テレ朝","テレビ東京","テレ東","フジテレビ","フジ","チバテレ","テレ玉","TOKYOMX","MX"];
for p in MAJORS {
if let Some(rest) = t.strip_prefix(p) {
let mut cs = rest.chars();
if let (Some(d), None) = (cs.next(), cs.next()) {
if matches!(d, '1'..='3') { return station_key_of(&t[..t.len() - d.len_utf8()]);}
}
}
}
station_key_of(&t)
}
fn same_station(a: &str, b: &str) -> bool { station_normalize(a) == station_normalize(b)}

fn time_window(fields: &HashMap<String, String>) -> Result<(i64, i64), String> {
// KeywordRuleOptions.TimeWindow; VALIDST is forced on by Effective.
if fields.contains_key("STUDIOSTARTMINUTE") || fields.contains_key("STUDIOWINDOWMINUTES") {
let start = fields.get("STUDIOSTARTMINUTE").and_then(|v| parse_dotnet_int(v))
.filter(|v| *v >= 0 && *v < 1440).ok_or_else(|| "時間帯の設定を確認してください。".to_string())?;
let length = fields.get("STUDIOWINDOWMINUTES").and_then(|v| parse_dotnet_int(v))
.filter(|v| *v >= 1 && *v <= 1440).ok_or_else(|| "時間帯の設定を確認してください。".to_string())?;
return Ok((start, length));
}
let hour = fields.get("STHOUR").and_then(|v| parse_dotnet_int(v)).unwrap_or(0);
let hours = fields.get("DRHOUR").and_then(|v| parse_dotnet_int(v)).unwrap_or(24);
if!(0..=23).contains(&hour) ||!(1..=24).contains(&hours) {
return Err("時間帯の設定を確認してください。".to_string());
}
Ok((hour * 60, hours * 60))
}

fn scan_terms(fields: &HashMap<String, String>, query: &str) -> Vec<String> {
// KeywordMatchEvidence.Terms.
if legacy_exact(fields) {
if query.is_empty() { return Vec::new();}
return vec![scan_clean(query)];
}
if fget(fields, "STUDIOIGNORESPACES") == Some("1") && fget(fields, "STUDIOREGEX")!= Some("1") {
let c = scan_compact(query);
if c.is_empty() { return Vec::new();}
return vec![c];
}
scan_clean(query).split(' ').filter(|s|!s.is_empty()).map(|s| s.to_string()).collect()
}

fn scan_test(fields: &HashMap<String, String>, text: &str, pattern: &str, cache: &mut HashMap<String, Option<regex::Regex>>) -> Result<bool, String> {
// KeywordMatchEvidence.Test.
if fget(fields, "STUDIOREGEX") == Some("1") || legacy_exact(fields) {
let re = cache.entry(pattern.to_string()).or_insert_with(|| {
regex::RegexBuilder::new(pattern).case_insensitive(true).build().ok()
});
let re = re.as_ref().ok_or_else(|| format!("正規表現を確認してください: {pattern}"))?;
return Ok(re.is_match(&scan_clean(text)));
}
let haystack = if fget(fields, "STUDIOIGNORESPACES") == Some("1") { scan_compact(text)} else { scan_clean(text)};
Ok(contains_oic(&haystack, pattern))
}

fn neg_hit(fields: &HashMap<String, String>, text: &str, neg: &str, cache: &mut HashMap<String, Option<regex::Regex>>) -> Result<bool, String> {
// The not-group handling in SearchRuleMatches: in regex (or legacy
// exact) mode the whole negative is one pattern; otherwise one outer
// paren pair is stripped and the |-separated alternatives are tested.
if fget(fields, "STUDIOREGEX") == Some("1") || legacy_exact(fields) {
return scan_test(fields, text, neg, cache);
}
let trimmed = neg.trim();
let inner = if trimmed.chars().count() >= 2 && trimmed.starts_with('(') && trimmed.ends_with(')') {
&trimmed[1..trimmed.len() - 1]
} else { trimmed};
for alt in inner.split('|') {
if scan_test(fields, text, alt.trim(), cache)? { return Ok(true);}
}
Ok(false)
}

fn split_not(cleaned_query: &str) -> Option<(&str, &str)> {
// Regex.Match(cleaned, @"^(.*?)\s+not\s+(.+)$", IgnoreCase). After
// Clean the only whitespace is single spaces, so the split point is
// the first " not " (ASCII case-insensitive) with a non-empty tail.
let bytes = cleaned_query.as_bytes();
if bytes.len() < 5 { return None;}
for i in 0..=(bytes.len() - 5) {
if bytes[i] == b' ' && bytes[i + 4] == b' '
&& bytes[i + 1].eq_ignore_ascii_case(&b'n')
&& bytes[i + 2].eq_ignore_ascii_case(&b'o')
&& bytes[i + 3].eq_ignore_ascii_case(&b't') {
let neg = &cleaned_query[i + 5..];
if!neg.is_empty() { return Some((&cleaned_query[..i], neg));}
}
}
None
}

fn text_match(fields: &HashMap<String, String>, text: &str, query: &str, cache: &mut HashMap<String, Option<regex::Regex>>) -> Result<bool, String> {
// The Text local function in SearchRuleMatches.
let cleaned = scan_clean(query);
let (yes, neg) = match split_not(&cleaned) {
Some((y, n)) => (y.to_string(), Some(n.to_string())),
None => (query.to_string(), None),
};
let words = scan_terms(fields, &yes);
let or = fget(fields, "MATCHOR") == Some("1");
let mut positive = words.is_empty();
if!words.is_empty() {
if or {
positive = false;
for w in &words { if scan_test(fields, text, w, cache)? { positive = true; break;}}
} else {
positive = true;
for w in &words { if!scan_test(fields, text, w, cache)? { positive = false; break;}}
}
}
if!positive { return Ok(false);}
match neg {
None => Ok(true),
Some(n) => Ok(!neg_hit(fields, text, &n, cache)?),
}
}

fn ng_terms(fields: &HashMap<String, String>) -> Result<Vec<String>, String> {
// KeywordRuleOptions.NgTerms.
if let Some(json) = fields.get("STUDIONGJSON") {
let parsed: Vec<String> = serde_json::from_str(json).map_err(|e| e.to_string())?;
return Ok(parsed);
}
Ok(fields.get("STUDIONG").cloned().unwrap_or_default()
.split(char::is_whitespace).filter(|s|!s.is_empty()).map(|s| s.to_string()).collect())
}
fn is_excluded(fields: &HashMap<String, String>, show: &ScanShowP) -> Result<bool, String> {
// KeywordRuleOptions.IsExcluded over whitespace-stripped title/detail.
let terms = ng_terms(fields)?;
let title = normalize_ng(&show.title);
let detail = normalize_ng(&show.description);
for t in &terms {
let n = normalize_ng(t);
if!n.is_empty() && (contains_oic(&title, &n) || contains_oic(&detail, &n)) { return Ok(true);}
}
Ok(false)
}

fn search_rule_matches(rule: &ScanRule, fields: &HashMap<String, String>, show: &ScanShowP, station_already_matched: bool, cache: &mut HashMap<String, Option<regex::Regex>>) -> Result<bool, String> {
if!rule.enabled { return Ok(false);}
if blocks_length(fields, show)? { return Ok(false);}
if fget(fields, "BC25") == Some("0") && is_rerun_title(&show.title) { return Ok(false);}
if!station_already_matched &&!rule.stations.is_empty() {
if!rule.stations.split(" / ").any(|s| same_station(s, &show.station)) { return Ok(false);}
}
if let Some(json) = fields.get("STUDIOSTATIONKEYS") {
let keys: Vec<String> = serde_json::from_str(json).map_err(|e| e.to_string())?;
let hit = keys.iter().any(|k| {
let last = k.rsplit(':').next().unwrap_or("");
parse_dotnet_int(last).map(|v| v == show.service_id).unwrap_or(false)
});
if!hit { return Ok(false);}
}
// Day and time-window checks use the JST wall clock (C# ToOffset(+9h)).
let jst = FixedOffset::east_opt(9 * 3600).unwrap();
let local = show.start.with_timezone(&jst);
if rule.days.is_empty() { return Ok(false);}
let day_char = ['日', '月', '火', '水', '木', '金', '土'][local.weekday().num_days_from_sunday() as usize];
if!rule.days.contains(day_char) { return Ok(false);}
let (wstart, wlen) = time_window(fields)?;
let local_min = local.hour() as i64 * 60 + local.minute() as i64;
if (local_min - wstart + 1440) % 1440 >= wlen { return Ok(false);}
if rule.title.trim().is_empty() && rule.detail.trim().is_empty() { return Ok(false);}
if!text_match(fields, &show.title, &rule.title, cache)? { return Ok(false);}
if!text_match(fields, &show.description, &rule.detail, cache)? { return Ok(false);}
if is_excluded(fields, show)? { return Ok(false);}
Ok(true)
}

fn run_scan(v: &serde_json::Value) -> Result<serde_json::Value, String> {
let station_already_matched = v.get("stationAlreadyMatched").and_then(|x| x.as_bool()).unwrap_or(false);
let rules: Vec<ScanRule> = serde_json::from_value(v.get("rules").cloned().ok_or("rules")?).map_err(|e| e.to_string())?;
let shows_in: Vec<ScanShow> = serde_json::from_value(v.get("shows").cloned().ok_or("shows")?).map_err(|e| e.to_string())?;
let mut shows: Vec<ScanShowP> = Vec::with_capacity(shows_in.len());
for s in &shows_in {
shows.push(ScanShowP {
key: s.key.clone(), service_id: s.service_id, station: s.station.clone(),
title: s.title.clone(), description: s.description.clone(),
start: DateTime::parse_from_rfc3339(&s.start).map_err(|e| e.to_string())?,
end: DateTime::parse_from_rfc3339(&s.end).map_err(|e| e.to_string())?,
});
}
// The C# scan only evaluates shows with End > Start.
let shows: Vec<&ScanShowP> = shows.iter().filter(|s| s.end > s.start).collect();
let mut matches = serde_json::Map::new();
let mut errors = serde_json::Map::new();
let mut cache: HashMap<String, Option<regex::Regex>> = HashMap::new();
for rule in &rules {
if!rule.enabled { continue;}
let fields = effective_fields(&rule.fields);
// Station-group pre-filter, mirroring KeywordScanCache: a rule
// only sees shows from stations it names (all shows when it
// names none).
let mut keys: Vec<String> = Vec::new();
let mut failure: Option<String> = None;
for show in &shows {
if!rule.stations.is_empty() &&!rule.stations.split(" / ").any(|st| same_station(st, &show.station)) { continue;}
match search_rule_matches(rule, &fields, show, station_already_matched, &mut cache) {
Ok(true) => keys.push(show.key.clone()),
Ok(false) => {}
Err(e) => { failure = Some(e); break;}
}
}
if let Some(e) = failure { errors.insert(rule.id.clone(), serde_json::json!(e));}
else { matches.insert(rule.id.clone(), serde_json::json!(keys));}
}
Ok(serde_json::json!({"type":"scan-result","matches":matches,"errors":errors}))
}


// ---- Worker mode: newline-delimited JSON on stdin/stdout ----
// {"type":"ping"} {"type":"init",now,options,history} {"type":"evaluate",query}
// {"type":"calibrate",baseline[,now,history]} {"type":"calibrateChaos",baseline[,now,history]}
// {"type":"loadOptions",home}
// {"type":"saveOptions",home,options}   (options in the PascalCase file shape)
fn worker() {
    let stdin = std::io::stdin();
    let mut out = std::io::stdout().lock();
    let mut session: Option<(Engine, Vec<Booking>, DateTime<FixedOffset>)> = None;
    for line in stdin.lock().lines() {
        let Ok(line) = line else { break };
        let line = line.trim();
        if line.is_empty() { continue; }
        let response = dispatch(&mut session, line);
        let _ = writeln!(out, "{response}");
        let _ = out.flush();
    }
}
fn dispatch(session: &mut Option<(Engine, Vec<Booking>, DateTime<FixedOffset>)>, line: &str) -> String {
    let v: serde_json::Value = match serde_json::from_str(line) { Ok(v) => v, Err(e) => return error_json(&e.to_string()) };
    let kind = v.get("type").and_then(|t| t.as_str()).unwrap_or("");
    let result: Result<serde_json::Value, String> = (|| {
        match kind {
            "ping" => Ok(serde_json::json!({"type":"pong","engine":"rust","algorithm":"quantum-cognition-v3-chaos"})),
            "init" => {
                let now = parse(v.get("now").and_then(|x| x.as_str()).ok_or("now")?);
                let options: Options = serde_json::from_value(v.get("options").cloned().ok_or("options")?).map_err(|e| e.to_string())?;
                let history: Vec<Booking> = serde_json::from_value(v.get("history").cloned().ok_or("history")?).map_err(|e| e.to_string())?;
                let engine = build_engine(&history, now, options);
                let count = engine.history.len();
                *session = Some((engine, history, now));
                Ok(serde_json::json!({"type":"ready","bookings":count}))
            }
            "evaluate" => {
                let (engine, _, _) = session.as_mut().ok_or("not initialized")?;
                let query: Query = serde_json::from_value(v.get("query").cloned().ok_or("query")?).map_err(|e| e.to_string())?;
                let mut r = engine.evaluate(&query);
                r["type"] = serde_json::json!("evaluation");
                r["classicalFactor"] = serde_json::json!(query.classical_factor);
                Ok(r)
            }
            "calibrate" => {
                let baseline_file: OptionsFile = serde_json::from_value(v.get("baseline").cloned().ok_or("baseline")?).map_err(|e| e.to_string())?;
                let (history, now) = match v.get("history") {
                    Some(h) => (serde_json::from_value::<Vec<Booking>>(h.clone()).map_err(|e| e.to_string())?,
                                v.get("now").and_then(|x| x.as_str()).map(parse).ok_or("now")?),
                    None => { let (_, h, n) = session.as_ref().ok_or("not initialized")?; (h.clone(), *n) }
                };
                let calibration = calibrate(&history, now, &baseline_file.engine());
                Ok(serde_json::json!({"type":"calibration","calibration":calibration}))
            }
            "calibrateChaos" => {
                let baseline_file: OptionsFile = serde_json::from_value(v.get("baseline").cloned().ok_or("baseline")?).map_err(|e| e.to_string())?;
                let (history, now) = match v.get("history") {
                    Some(h) => (serde_json::from_value::<Vec<Booking>>(h.clone()).map_err(|e| e.to_string())?,
                                v.get("now").and_then(|x| x.as_str()).map(parse).ok_or("now")?),
                    None => { let (_, h, n) = session.as_ref().ok_or("not initialized")?; (h.clone(), *n) }
                };
                let calibration = calibrate_chaos(&history, now, &baseline_file.engine());
                Ok(serde_json::json!({"type":"chaosCalibration","calibration":calibration}))
            }
            "allocate" => {
                let prep = v.get("preparationSeconds").and_then(|x| x.as_i64()).ok_or("preparationSeconds")?;
                let tuners: Vec<STuner> = serde_json::from_value(v.get("tuners").cloned().ok_or("tuners")?).map_err(|e| e.to_string())?;
                let existing: Vec<SBooking> = serde_json::from_value(v.get("existing").cloned().ok_or("existing")?).map_err(|e| e.to_string())?;
                let added: SAdded = serde_json::from_value(v.get("added").cloned().ok_or("added")?).map_err(|e| e.to_string())?;
                Ok(serde_json::json!({"type":"allocation","feasible":can_allocate(&tuners, &existing, &added, prep)}))
            }
            "preserve" => {
                let prep = v.get("preparationSeconds").and_then(|x| x.as_i64()).ok_or("preparationSeconds")?;
                let tuners: Vec<STuner> = serde_json::from_value(v.get("tuners").cloned().ok_or("tuners")?).map_err(|e| e.to_string())?;
                let bookings: Vec<SBooking> = serde_json::from_value(v.get("bookings").cloned().ok_or("bookings")?).map_err(|e| e.to_string())?;
                let start = v.get("start").and_then(|x| x.as_str()).ok_or("start")?;
                let end = v.get("end").and_then(|x| x.as_str()).ok_or("end")?;
                let reserve = v.get("reserve").and_then(|x| x.as_i64()).ok_or("reserve")?;
                Ok(serde_json::json!({"type":"preservation","ok":can_preserve(&tuners, &bookings, start, end, prep, reserve)}))
            }
            "plan" => {
                let prep = v.get("preparationSeconds").and_then(|x| x.as_i64()).ok_or("preparationSeconds")?;
                let tuners: Vec<STuner> = serde_json::from_value(v.get("tuners").cloned().ok_or("tuners")?).map_err(|e| e.to_string())?;
                let bookings: Vec<SBooking> = serde_json::from_value(v.get("bookings").cloned().ok_or("bookings")?).map_err(|e| e.to_string())?;
                let mut assignments = serde_json::Map::new();
                for (id, driver) in planned_drivers(&tuners, &bookings, prep) { assignments.insert(id, serde_json::json!(driver)); }
                Ok(serde_json::json!({"type":"plan","assignments":assignments}))
            }
            "planDist" => {
                let prep = v.get("preparationSeconds").and_then(|x| x.as_i64()).ok_or("preparationSeconds")?;
                let tuners: Vec<STuner> = serde_json::from_value(v.get("tuners").cloned().ok_or("tuners")?).map_err(|e| e.to_string())?;
                let bookings: Vec<SBooking> = serde_json::from_value(v.get("bookings").cloned().ok_or("bookings")?).map_err(|e| e.to_string())?;
                let (pairs, stats) = planned_drivers_dist(&tuners, &bookings, prep);
                let mut assignments = serde_json::Map::new();
                for (id, driver) in pairs { assignments.insert(id, serde_json::json!(driver)); }
                let scores: Vec<serde_json::Value> = stats.iter().map(|(driver, s)| serde_json::json!({"driver":driver,"usage":s.usage,"minutes":s.minutes,"failures":s.failures})).collect();
                Ok(serde_json::json!({"type":"planDist","assignments":assignments,"scores":scores}))
            }
            "scan" => run_scan(&v),
            "loadOptions" => {
                let home = v.get("home").and_then(|x| x.as_str()).ok_or("home")?;
                let options = load_options(home)?;
                Ok(serde_json::json!({"type":"options","options":options}))
            }
            "saveOptions" => {
                let home = v.get("home").and_then(|x| x.as_str()).ok_or("home")?;
                let options: OptionsFile = serde_json::from_value(v.get("options").cloned().ok_or("options")?).map_err(|e| e.to_string())?;
                save_options(home, &options)?;
                Ok(serde_json::json!({"type":"saved"}))
            }
            "dataVerify" => {
                let payload = v.get("payload").cloned().ok_or("payload")?;
                Ok(serde_json::json!({"type":"dataVerification","canonical":canonical_json(&payload)}))
            }
"dataWrite" => {
    let path = v.get("path").and_then(|x| x.as_str()).ok_or("path")?;
    let text = v.get("text").and_then(|x| x.as_str()).ok_or("text")?;
    durable_write_json(path, text)?;
    Ok(serde_json::json!({"type":"dataWritten"}))
}
            _ => Err(format!("unknown type: {kind}")),
        }
    })();
    match result { Ok(v) => v.to_string(), Err(m) => error_json(&m) }
}

// ---- Canonical JSON for the data-layer compare (stage 2c) ----
// Byte-for-byte match with the C# oracle in DataWorker.cs:
// object keys sorted by UTF-16 code-unit order (StringComparer.Ordinal),
// strings serialized with JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
// numbers normalized like NormalizeNumber (integers plain; doubles via
// the .NET "R" round-trip format with a lowercase, plus-free exponent).
// Generated empirically from the C# oracle (JavaScriptEncoder.UnsafeRelaxedJsonEscaping),
// escape table over U+0000..U+FFFF, 2026-12-06. Ranges of code points that must be
// emitted as \uXXXX (uppercase hex). Short escapes (\b \t \n \f \r \" \\) are handled
// separately; lone surrogates cannot occur in a Rust String.
static ESCAPE_RANGES: &[(u32, u32)] = &[
    (0x0000, 0x001F),
    (0x0022, 0x0022),
    (0x005C, 0x005C),
    (0x007F, 0x00A0),
    (0x0378, 0x0379),
    (0x0380, 0x0383),
    (0x038B, 0x038B),
    (0x038D, 0x038D),
    (0x03A2, 0x03A2),
    (0x0530, 0x0530),
    (0x0557, 0x0558),
    (0x058B, 0x058C),
    (0x0590, 0x0590),
    (0x05C8, 0x05CF),
    (0x05EB, 0x05EE),
    (0x05F5, 0x05FF),
    (0x070E, 0x070E),
    (0x074B, 0x074C),
    (0x07B2, 0x07BF),
    (0x07FB, 0x07FC),
    (0x082E, 0x082F),
    (0x083F, 0x083F),
    (0x085C, 0x085D),
    (0x085F, 0x085F),
    (0x086B, 0x086F),
    (0x088F, 0x088F),
    (0x0892, 0x0897),
    (0x0984, 0x0984),
    (0x098D, 0x098E),
    (0x0991, 0x0992),
    (0x09A9, 0x09A9),
    (0x09B1, 0x09B1),
    (0x09B3, 0x09B5),
    (0x09BA, 0x09BB),
    (0x09C5, 0x09C6),
    (0x09C9, 0x09CA),
    (0x09CF, 0x09D6),
    (0x09D8, 0x09DB),
    (0x09DE, 0x09DE),
    (0x09E4, 0x09E5),
    (0x09FF, 0x0A00),
    (0x0A04, 0x0A04),
    (0x0A0B, 0x0A0E),
    (0x0A11, 0x0A12),
    (0x0A29, 0x0A29),
    (0x0A31, 0x0A31),
    (0x0A34, 0x0A34),
    (0x0A37, 0x0A37),
    (0x0A3A, 0x0A3B),
    (0x0A3D, 0x0A3D),
    (0x0A43, 0x0A46),
    (0x0A49, 0x0A4A),
    (0x0A4E, 0x0A50),
    (0x0A52, 0x0A58),
    (0x0A5D, 0x0A5D),
    (0x0A5F, 0x0A65),
    (0x0A77, 0x0A80),
    (0x0A84, 0x0A84),
    (0x0A8E, 0x0A8E),
    (0x0A92, 0x0A92),
    (0x0AA9, 0x0AA9),
    (0x0AB1, 0x0AB1),
    (0x0AB4, 0x0AB4),
    (0x0ABA, 0x0ABB),
    (0x0AC6, 0x0AC6),
    (0x0ACA, 0x0ACA),
    (0x0ACE, 0x0ACF),
    (0x0AD1, 0x0ADF),
    (0x0AE4, 0x0AE5),
    (0x0AF2, 0x0AF8),
    (0x0B00, 0x0B00),
    (0x0B04, 0x0B04),
    (0x0B0D, 0x0B0E),
    (0x0B11, 0x0B12),
    (0x0B29, 0x0B29),
    (0x0B31, 0x0B31),
    (0x0B34, 0x0B34),
    (0x0B3A, 0x0B3B),
    (0x0B45, 0x0B46),
    (0x0B49, 0x0B4A),
    (0x0B4E, 0x0B54),
    (0x0B58, 0x0B5B),
    (0x0B5E, 0x0B5E),
    (0x0B64, 0x0B65),
    (0x0B78, 0x0B81),
    (0x0B84, 0x0B84),
    (0x0B8B, 0x0B8D),
    (0x0B91, 0x0B91),
    (0x0B96, 0x0B98),
    (0x0B9B, 0x0B9B),
    (0x0B9D, 0x0B9D),
    (0x0BA0, 0x0BA2),
    (0x0BA5, 0x0BA7),
    (0x0BAB, 0x0BAD),
    (0x0BBA, 0x0BBD),
    (0x0BC3, 0x0BC5),
    (0x0BC9, 0x0BC9),
    (0x0BCE, 0x0BCF),
    (0x0BD1, 0x0BD6),
    (0x0BD8, 0x0BE5),
    (0x0BFB, 0x0BFF),
    (0x0C0D, 0x0C0D),
    (0x0C11, 0x0C11),
    (0x0C29, 0x0C29),
    (0x0C3A, 0x0C3B),
    (0x0C45, 0x0C45),
    (0x0C49, 0x0C49),
    (0x0C4E, 0x0C54),
    (0x0C57, 0x0C57),
    (0x0C5B, 0x0C5C),
    (0x0C5E, 0x0C5F),
    (0x0C64, 0x0C65),
    (0x0C70, 0x0C76),
    (0x0C8D, 0x0C8D),
    (0x0C91, 0x0C91),
    (0x0CA9, 0x0CA9),
    (0x0CB4, 0x0CB4),
    (0x0CBA, 0x0CBB),
    (0x0CC5, 0x0CC5),
    (0x0CC9, 0x0CC9),
    (0x0CCE, 0x0CD4),
    (0x0CD7, 0x0CDC),
    (0x0CDF, 0x0CDF),
    (0x0CE4, 0x0CE5),
    (0x0CF0, 0x0CF0),
    (0x0CF4, 0x0CFF),
    (0x0D0D, 0x0D0D),
    (0x0D11, 0x0D11),
    (0x0D45, 0x0D45),
    (0x0D49, 0x0D49),
    (0x0D50, 0x0D53),
    (0x0D64, 0x0D65),
    (0x0D80, 0x0D80),
    (0x0D84, 0x0D84),
    (0x0D97, 0x0D99),
    (0x0DB2, 0x0DB2),
    (0x0DBC, 0x0DBC),
    (0x0DBE, 0x0DBF),
    (0x0DC7, 0x0DC9),
    (0x0DCB, 0x0DCE),
    (0x0DD5, 0x0DD5),
    (0x0DD7, 0x0DD7),
    (0x0DE0, 0x0DE5),
    (0x0DF0, 0x0DF1),
    (0x0DF5, 0x0E00),
    (0x0E3B, 0x0E3E),
    (0x0E5C, 0x0E80),
    (0x0E83, 0x0E83),
    (0x0E85, 0x0E85),
    (0x0E8B, 0x0E8B),
    (0x0EA4, 0x0EA4),
    (0x0EA6, 0x0EA6),
    (0x0EBE, 0x0EBF),
    (0x0EC5, 0x0EC5),
    (0x0EC7, 0x0EC7),
    (0x0ECF, 0x0ECF),
    (0x0EDA, 0x0EDB),
    (0x0EE0, 0x0EFF),
    (0x0F48, 0x0F48),
    (0x0F6D, 0x0F70),
    (0x0F98, 0x0F98),
    (0x0FBD, 0x0FBD),
    (0x0FCD, 0x0FCD),
    (0x0FDB, 0x0FFF),
    (0x10C6, 0x10C6),
    (0x10C8, 0x10CC),
    (0x10CE, 0x10CF),
    (0x1249, 0x1249),
    (0x124E, 0x124F),
    (0x1257, 0x1257),
    (0x1259, 0x1259),
    (0x125E, 0x125F),
    (0x1289, 0x1289),
    (0x128E, 0x128F),
    (0x12B1, 0x12B1),
    (0x12B6, 0x12B7),
    (0x12BF, 0x12BF),
    (0x12C1, 0x12C1),
    (0x12C6, 0x12C7),
    (0x12D7, 0x12D7),
    (0x1311, 0x1311),
    (0x1316, 0x1317),
    (0x135B, 0x135C),
    (0x137D, 0x137F),
    (0x139A, 0x139F),
    (0x13F6, 0x13F7),
    (0x13FE, 0x13FF),
    (0x1680, 0x1680),
    (0x169D, 0x169F),
    (0x16F9, 0x16FF),
    (0x1716, 0x171E),
    (0x1737, 0x173F),
    (0x1754, 0x175F),
    (0x176D, 0x176D),
    (0x1771, 0x1771),
    (0x1774, 0x177F),
    (0x17DE, 0x17DF),
    (0x17EA, 0x17EF),
    (0x17FA, 0x17FF),
    (0x181A, 0x181F),
    (0x1879, 0x187F),
    (0x18AB, 0x18AF),
    (0x18F6, 0x18FF),
    (0x191F, 0x191F),
    (0x192C, 0x192F),
    (0x193C, 0x193F),
    (0x1941, 0x1943),
    (0x196E, 0x196F),
    (0x1975, 0x197F),
    (0x19AC, 0x19AF),
    (0x19CA, 0x19CF),
    (0x19DB, 0x19DD),
    (0x1A1C, 0x1A1D),
    (0x1A5F, 0x1A5F),
    (0x1A7D, 0x1A7E),
    (0x1A8A, 0x1A8F),
    (0x1A9A, 0x1A9F),
    (0x1AAE, 0x1AAF),
    (0x1ACF, 0x1AFF),
    (0x1B4D, 0x1B4F),
    (0x1B7F, 0x1B7F),
    (0x1BF4, 0x1BFB),
    (0x1C38, 0x1C3A),
    (0x1C4A, 0x1C4C),
    (0x1C89, 0x1C8F),
    (0x1CBB, 0x1CBC),
    (0x1CC8, 0x1CCF),
    (0x1CFB, 0x1CFF),
    (0x1F16, 0x1F17),
    (0x1F1E, 0x1F1F),
    (0x1F46, 0x1F47),
    (0x1F4E, 0x1F4F),
    (0x1F58, 0x1F58),
    (0x1F5A, 0x1F5A),
    (0x1F5C, 0x1F5C),
    (0x1F5E, 0x1F5E),
    (0x1F7E, 0x1F7F),
    (0x1FB5, 0x1FB5),
    (0x1FC5, 0x1FC5),
    (0x1FD4, 0x1FD5),
    (0x1FDC, 0x1FDC),
    (0x1FF0, 0x1FF1),
    (0x1FF5, 0x1FF5),
    (0x1FFF, 0x200A),
    (0x2028, 0x2029),
    (0x202F, 0x202F),
    (0x205F, 0x205F),
    (0x2065, 0x2065),
    (0x2072, 0x2073),
    (0x208F, 0x208F),
    (0x209D, 0x209F),
    (0x20C1, 0x20CF),
    (0x20F1, 0x20FF),
    (0x218C, 0x218F),
    (0x2427, 0x243F),
    (0x244B, 0x245F),
    (0x2B74, 0x2B75),
    (0x2B96, 0x2B96),
    (0x2CF4, 0x2CF8),
    (0x2D26, 0x2D26),
    (0x2D28, 0x2D2C),
    (0x2D2E, 0x2D2F),
    (0x2D68, 0x2D6E),
    (0x2D71, 0x2D7E),
    (0x2D97, 0x2D9F),
    (0x2DA7, 0x2DA7),
    (0x2DAF, 0x2DAF),
    (0x2DB7, 0x2DB7),
    (0x2DBF, 0x2DBF),
    (0x2DC7, 0x2DC7),
    (0x2DCF, 0x2DCF),
    (0x2DD7, 0x2DD7),
    (0x2DDF, 0x2DDF),
    (0x2E5E, 0x2E7F),
    (0x2E9A, 0x2E9A),
    (0x2EF4, 0x2EFF),
    (0x2FD6, 0x2FEF),
    (0x2FFC, 0x3000),
    (0x3040, 0x3040),
    (0x3097, 0x3098),
    (0x3100, 0x3104),
    (0x3130, 0x3130),
    (0x318F, 0x318F),
    (0x31E4, 0x31EF),
    (0x321F, 0x321F),
    (0xA48D, 0xA48F),
    (0xA4C7, 0xA4CF),
    (0xA62C, 0xA63F),
    (0xA6F8, 0xA6FF),
    (0xA7CB, 0xA7CF),
    (0xA7D2, 0xA7D2),
    (0xA7D4, 0xA7D4),
    (0xA7DA, 0xA7F1),
    (0xA82D, 0xA82F),
    (0xA83A, 0xA83F),
    (0xA878, 0xA87F),
    (0xA8C6, 0xA8CD),
    (0xA8DA, 0xA8DF),
    (0xA954, 0xA95E),
    (0xA97D, 0xA97F),
    (0xA9CE, 0xA9CE),
    (0xA9DA, 0xA9DD),
    (0xA9FF, 0xA9FF),
    (0xAA37, 0xAA3F),
    (0xAA4E, 0xAA4F),
    (0xAA5A, 0xAA5B),
    (0xAAC3, 0xAADA),
    (0xAAF7, 0xAB00),
    (0xAB07, 0xAB08),
    (0xAB0F, 0xAB10),
    (0xAB17, 0xAB1F),
    (0xAB27, 0xAB27),
    (0xAB2F, 0xAB2F),
    (0xAB6C, 0xAB6F),
    (0xABEE, 0xABEF),
    (0xABFA, 0xABFF),
    (0xD7A4, 0xD7AF),
    (0xD7C7, 0xD7CA),
    (0xD7FC, 0xD7FF),
    (0xE000, 0xF8FF),
    (0xFA6E, 0xFA6F),
    (0xFADA, 0xFAFF),
    (0xFB07, 0xFB12),
    (0xFB18, 0xFB1C),
    (0xFB37, 0xFB37),
    (0xFB3D, 0xFB3D),
    (0xFB3F, 0xFB3F),
    (0xFB42, 0xFB42),
    (0xFB45, 0xFB45),
    (0xFBC3, 0xFBD2),
    (0xFD90, 0xFD91),
    (0xFDC8, 0xFDCE),
    (0xFDD0, 0xFDEF),
    (0xFE1A, 0xFE1F),
    (0xFE53, 0xFE53),
    (0xFE67, 0xFE67),
    (0xFE6C, 0xFE6F),
    (0xFE75, 0xFE75),
    (0xFEFD, 0xFF00),
    (0xFFBF, 0xFFC1),
    (0xFFC8, 0xFFC9),
    (0xFFD0, 0xFFD1),
    (0xFFD8, 0xFFD9),
    (0xFFDD, 0xFFDF),
    (0xFFE7, 0xFFE7),
    (0xFFEF, 0xFFF8),
    (0xFFFE, 0xFFFF),
];

fn needs_unicode_escape(cp: u32) -> bool {
    ESCAPE_RANGES.binary_search_by(|&(lo, hi)| {
        if cp < lo { std::cmp::Ordering::Greater }
        else if cp > hi { std::cmp::Ordering::Less }
        else { std::cmp::Ordering::Equal }
    }).is_ok()
}

fn escape_canonical_string(value: &str, out: &mut String) {
    out.push('"');
    for ch in value.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\u{0008}' => out.push_str("\\b"),
            '\u{000C}' => out.push_str("\\f"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c => {
                let cp = c as u32;
                if cp < 0x10000 {
                    if needs_unicode_escape(cp) {
                        out.push_str(&format!("\\u{:04X}", cp));
                    } else {
                        out.push(c);
                    }
                } else {
                    // The oracle escapes every non-BMP character as a
                    // UTF-16 surrogate pair of \\uXXXX escapes (verified
                    // on 4194 sampled astral code points, zero raw).
                    let v = cp - 0x10000;
                    out.push_str(&format!("\\u{:04X}\\u{:04X}", 0xD800 + (v >> 10), 0xDC00 + (v & 0x3FF)));
                }
            }
        }
    }
    out.push('"');
}

// Formats an f64 exactly like the oracle's NormalizeNumber fallback:
// double.ToString("R") with 'E' lowered and '+' stripped. The shortest
// round-trip digits are taken from serde_json's ryu rendering and
// re-rendered with the .NET general-format layout: fixed notation for
// a leading-digit exponent in [-4, 16], scientific outside it, with
// the exponent padded to at least two digits.
fn format_double_r(value: f64) -> String {
    if value.is_nan() { return "NaN".to_string(); }
    if value.is_infinite() { return if value < 0.0 { "-Infinity".to_string() } else { "Infinity".to_string() }; }
    if value == 0.0 { return if value.is_sign_negative() { "-0".to_string() } else { "0".to_string() }; }
    let rendered = serde_json::Number::from_f64(value).map(|n| n.to_string()).unwrap_or_else(|| "0".to_string());
    let negative = rendered.starts_with('-');
    let body = rendered.trim_start_matches('-');
    let (mantissa, exp_part) = match body.split_once(['e', 'E']) {
        Some((m, e)) => (m, e.parse::<i32>().unwrap_or(0)),
        None => (body, 0),
    };
    let (int_part, frac_part) = match mantissa.split_once('.') {
        Some((i, f)) => (i, f),
        None => (mantissa, ""),
    };
    let all = format!("{}{}", int_part, frac_part);
    let bytes = all.as_bytes();
    let first = bytes.iter().position(|&b| b != b'0').unwrap_or(bytes.len() - 1);
    let mut digits = all[first..].to_string();
    while digits.len() > 1 && digits.ends_with('0') { digits.pop(); }
    let lead_exp = (all.len() as i32 - 1 - first as i32) + exp_part - frac_part.len() as i32;
    let mut out = String::new();
    if negative { out.push('-'); }
    if (-4..=16).contains(&lead_exp) {
        if lead_exp >= 0 {
            let int_len = (lead_exp + 1) as usize;
            if digits.len() <= int_len {
                out.push_str(&digits);
                for _ in 0..(int_len - digits.len()) { out.push('0'); }
            } else {
                out.push_str(&digits[..int_len]);
                out.push('.');
                out.push_str(&digits[int_len..]);
            }
        } else {
            out.push_str("0.");
            for _ in 0..(-lead_exp - 1) { out.push('0'); }
            out.push_str(&digits);
        }
    } else {
        out.push_str(&digits[..1]);
        if digits.len() > 1 {
            out.push('.');
            out.push_str(&digits[1..]);
        }
        out.push('e');
        if lead_exp < 0 { out.push('-'); }
        let magnitude = lead_exp.unsigned_abs();
        if magnitude < 10 { out.push('0'); }
        out.push_str(&magnitude.to_string());
    }
    out
}

fn canonical_number(number: &serde_json::Number) -> String {
    // Mirror NormalizeNumber on the raw literal: JsonElement.TryGetInt64 /
    // TryGetUInt64 only succeed for plain integer literals, everything
    // else goes through GetDouble and the "R" format. The raw text is
    // available because serde_json is built with arbitrary_precision.
    let raw = number.as_str();
    let digits = raw.strip_prefix('-').unwrap_or(raw);
    if !digits.is_empty() && digits.bytes().all(|b| b.is_ascii_digit()) {
        if let Ok(i) = raw.parse::<i64>() { return i.to_string(); }
        if let Ok(u) = raw.parse::<u64>() { return u.to_string(); }
    }
    if let Ok(f) = raw.parse::<f64>() { return format_double_r(f); }
    number.to_string()
}

fn write_canonical(value: &serde_json::Value, out: &mut String) {
    match value {
        serde_json::Value::Object(map) => {
            let mut entries: Vec<(&String, &serde_json::Value)> = map.iter().collect();
            entries.sort_by(|a, b| {
                let ka: Vec<u16> = a.0.encode_utf16().collect();
                let kb: Vec<u16> = b.0.encode_utf16().collect();
                ka.cmp(&kb)
            });
            out.push('{');
            for (i, (key, item)) in entries.iter().enumerate() {
                if i > 0 { out.push(','); }
                escape_canonical_string(key, out);
                out.push(':');
                write_canonical(item, out);
            }
            out.push('}');
        }
        serde_json::Value::Array(items) => {
            out.push('[');
            for (i, item) in items.iter().enumerate() {
                if i > 0 { out.push(','); }
                write_canonical(item, out);
            }
            out.push(']');
        }
        serde_json::Value::String(text) => escape_canonical_string(text, out),
        serde_json::Value::Number(number) => out.push_str(&canonical_number(number)),
        serde_json::Value::Bool(true) => out.push_str("true"),
        serde_json::Value::Bool(false) => out.push_str("false"),
        serde_json::Value::Null => out.push_str("null"),
    }
}

fn canonical_json(value: &serde_json::Value) -> String {
    let mut out = String::new();
    write_canonical(value, &mut out);
    out
}

fn error_json(message: &str) -> String {
    let code = if message.starts_with("unrecoverable:") { "durable-json-unrecoverable" } else { "worker-error" };
    serde_json::json!({"type":"error","code":code,"message":message}).to_string()
}

fn main() {
    let arg = std::env::args().nth(1).expect("usage: quantum-core-rs <fixture.json> | worker");
    if arg == "worker" { worker(); return; }
    let fixture: Fixture = serde_json::from_str(&std::fs::read_to_string(&arg).expect("read fixture")).expect("parse fixture");
    let now = parse(&fixture.now);
    let mut engine = build_engine(&fixture.history, now, fixture.options);
    let results: Vec<serde_json::Value> = fixture.queries.iter().map(|q| engine.evaluate(q)).collect();
    let calibration = calibrate(&fixture.history, now, &fixture.options);
    let chaos_calibration = calibrate_chaos(&fixture.history, now, &fixture.options);
    println!("{}", serde_json::to_string_pretty(&serde_json::json!({"results":results,"calibration":calibration,"chaosCalibration":chaos_calibration})).unwrap());
}

fn durable_json_valid(bytes: &[u8]) -> bool {
    match serde_json::from_slice::<serde_json::Value>(bytes) {
        Ok(value) => value.is_object() || value.is_array(),
        Err(_) => false,
    }
}

// ---- Durable JSON storage ----
// Mirrors DurableJson.Write/Recover on the C# side, with the recovery
// rules agreed on 2026-12-10. Recovery and save for a path are
// serialized through one lock (the worker loop is single-threaded,
// but the lock keeps the pairing explicit if that ever changes).
fn durable_gate() -> &'static std::sync::Mutex<()> {
    static GATE: std::sync::OnceLock<std::sync::Mutex<()>> = std::sync::OnceLock::new();
    GATE.get_or_init(|| std::sync::Mutex::new(()))
}

enum DurableProbe {
    Valid,
    Missing,
    Corrupt,
    Io(String),
}

// Reads and validates one file. Only a genuine NotFound counts as
// missing: an access-denied or sharing-violation error must surface
// as an error, never be mistaken for "no file" (which would let a
// caller overwrite live data with defaults).
fn durable_probe(path: &std::path::Path) -> DurableProbe {
    match std::fs::read(path) {
        Ok(bytes) => {
            if durable_json_valid(&bytes) {
                DurableProbe::Valid
            } else {
                DurableProbe::Corrupt
            }
        }
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => DurableProbe::Missing,
        Err(e) => DurableProbe::Io(e.to_string()),
    }
}

fn durable_unique() -> u128 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_nanos())
        .unwrap_or(0)
}

// Restores the body from the backup bytes: write to a unique temp
// file in the same directory, sync it to disk, then rename it over
// the (absent) body. The .bak itself is left untouched, and the
// restore is synced like the C# side's WriteThrough restore.
fn durable_restore(path: &std::path::Path, backup: &std::path::Path) -> Result<(), String> {
    use std::io::Write;
    let bytes = std::fs::read(backup).map_err(|e| e.to_string())?;
    if !durable_json_valid(&bytes) {
        return Err(format!("unrecoverable: backup for {} is not valid JSON", path.display()));
    }
    let temp = format!("{}.{:x}.tmp", path.display(), durable_unique());
    let written = (|| -> Result<(), String> {
        let mut file = std::fs::File::create(&temp).map_err(|e| e.to_string())?;
        file.write_all(&bytes).map_err(|e| e.to_string())?;
        file.sync_all().map_err(|e| e.to_string())?;
        Ok(())
    })();
    if let Err(e) = written {
        let _ = std::fs::remove_file(&temp);
        return Err(e);
    }
    if let Err(e) = std::fs::rename(&temp, path) {
        let _ = std::fs::remove_file(&temp);
        return Err(e.to_string());
    }
    Ok(())
}

// Restore a valid backup without making the body temporarily absent.
// Only two absent files represent a fresh start.
fn durable_recover(path: &std::path::Path) -> Result<(), String> {
    let backup = std::path::PathBuf::from(format!("{}.bak", path.display()));
    match durable_probe(path) {
        DurableProbe::Valid => Ok(()),
        DurableProbe::Io(e) => Err(format!("io error reading {}: {}", path.display(), e)),
        DurableProbe::Missing => match durable_probe(&backup) {
            DurableProbe::Valid => durable_restore(path, &backup),
            DurableProbe::Missing => Ok(()),
            DurableProbe::Corrupt => Err(format!(
                "unrecoverable: {} is missing and its backup is corrupt; the backup was preserved",
                path.display()
            )),
            DurableProbe::Io(e) => Err(format!("io error reading {}: {}", backup.display(), e)),
        },
        DurableProbe::Corrupt => match durable_probe(&backup) {
            DurableProbe::Valid => durable_restore(path, &backup),
            DurableProbe::Missing | DurableProbe::Corrupt => Err(format!(
                "unrecoverable: {} is corrupt and has no readable backup; both paths were preserved",
                path.display()
            )),
            DurableProbe::Io(e) => Err(format!("io error reading {}: {}", backup.display(), e)),
        },
    }
}

// ReplaceFileW: atomically replaces the body with the temp file and
// keeps the previous body as the backup file — the same operation
// C# File.Replace performs, so a save never passes through a state
// where the data sits only in .bak.
#[cfg(windows)]
fn durable_replace_file(body: &std::path::Path, temp: &std::path::Path, backup: &std::path::Path) -> Result<(), String> {
    use std::os::windows::ffi::OsStrExt;
    fn wide(path: &std::path::Path) -> Vec<u16> {
        path.as_os_str().encode_wide().chain(std::iter::once(0)).collect()
    }
    #[link(name = "kernel32")]
    extern "system" {
        fn ReplaceFileW(
            replaced: *const u16,
            replacement: *const u16,
            backup: *const u16,
            flags: u32,
            exclude: *mut std::ffi::c_void,
            reserved: *mut std::ffi::c_void,
        ) -> i32;
    }
    let body_w = wide(body);
    let temp_w = wide(temp);
    let backup_w = wide(backup);
    let ok = unsafe {
        ReplaceFileW(body_w.as_ptr(), temp_w.as_ptr(), backup_w.as_ptr(), 0, std::ptr::null_mut(), std::ptr::null_mut())
    };
    if ok == 0 {
        Err(std::io::Error::last_os_error().to_string())
    } else {
        Ok(())
    }
}

#[cfg(not(windows))]
fn durable_replace_file(body: &std::path::Path, temp: &std::path::Path, backup: &std::path::Path) -> Result<(), String> {
    // Non-Windows fallback (the worker ships for Windows; this keeps
    // the crate building elsewhere): rotate through .bak like the
    // old implementation did.
    if body.exists() {
        std::fs::rename(body, backup).map_err(|e| e.to_string())?;
        if let Err(e) = std::fs::rename(temp, body) {
            let _ = std::fs::rename(backup, body);
            return Err(e.to_string());
        }
        Ok(())
    } else {
        std::fs::rename(temp, body).map_err(|e| e.to_string())
    }
}

// Mirrors DurableJson.Write: parse-check first (an invalid payload is
// an error, never a write), create the directory, recover, write the
// text to a unique temp file with an fsync, then move it into place
// keeping the previous file as .bak. The final step is ReplaceFileW
// when the body exists (same as C# File.Replace), so there is no
// window where the body is missing; the first creation is a plain
// rename of the synced temp file.
fn durable_write_json(path: &str, text: &str) -> Result<(), String> {
    let parsed: serde_json::Value = serde_json::from_str(text).map_err(|e| e.to_string())?;
    if !parsed.is_object() && !parsed.is_array() {
        return Err("root must be an object or array".to_string());
    }
    let path = std::path::Path::new(path);
    if let Some(dir) = path.parent() {
        std::fs::create_dir_all(dir).map_err(|e| e.to_string())?;
    }
    let _guard = durable_gate().lock().unwrap_or_else(|p| p.into_inner());
    durable_recover(path)?;
    let temp = format!("{}.{:x}.tmp", path.display(), durable_unique());
    {
        use std::io::Write;
        let mut file = std::fs::File::create(&temp).map_err(|e| e.to_string())?;
        file.write_all(text.as_bytes()).map_err(|e| e.to_string())?;
        file.sync_all().map_err(|e| e.to_string())?;
    }
    let backup = std::path::PathBuf::from(format!("{}.bak", path.display()));
    let result = if path.exists() {
        durable_replace_file(path, std::path::Path::new(&temp), &backup)
    } else {
        std::fs::rename(&temp, path).map_err(|e| e.to_string())
    };
    if result.is_err() {
        let _ = std::fs::remove_file(&temp);
    }
    result
}
