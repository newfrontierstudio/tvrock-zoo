namespace TsScheduler;

// Self-test for the 1.3.4 recording-destination model (ported from
// Hermes 0.1.14): ordered rows with filters in
// recording-destinations.json, one-time migration, and the routing rule.
internal static class RecordingDestinationTests
{
    internal static int Run()
    {
        string? previous = RecordingDestinations.TestHome;
        string root = Path.Combine(Path.GetTempPath(), "zoo-dest-" + Guid.NewGuid().ToString("N"));
        try
        {
            RecordingDestinations.TestHome = root;
            Directory.CreateDirectory(root);
            string dirA = Path.Combine(root, "a"), dirB = Path.Combine(root, "b"), dirC = Path.Combine(root, "c");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            Directory.CreateDirectory(dirC);

            // Fresh state: exactly one row, taken from recorded-folder.txt.
            File.WriteAllText(Path.Combine(root, "recorded-folder.txt"), dirA);
            var fresh = RecordingDestinations.Load();
            Check(fresh.Count == 1 && Same(fresh[0].Path, dirA), "fresh state has the primary row only");

            // Save / load roundtrip keeps order and filter contents.
            RecordingDestinations.Save([
                new(dirA, new([], [], 0)),
                new(dirB, new([], ["ニュース"], 0)),
                new(dirC, new(["rule-1"], [], 2.5)),
            ]);
            var loaded = RecordingDestinations.Load();
            Check(loaded.Count == 3 && Same(loaded[1].Path, dirB) && loaded[1].Filter.Words.Contains("ニュース") && loaded[2].Filter.Rules.Contains("rule-1") && loaded[2].Filter.MinFreeGB == 2.5, "roundtrip preserves order, words, rules, threshold");
            Check(File.ReadAllText(Path.Combine(root, "recorded-folder.txt")) == dirA, "row 1 is mirrored to recorded-folder.txt");
            Check(File.ReadAllText(RecordingDestinations.StorePath).Contains("\"path\""), "store uses the new format");

            // Word filter: the earliest matching row wins.
            Check(Same(RecordingDestinations.Route(dirA, "今夜のニュース特集"), dirB), "word filter routes to the matching row");
            // Rule filter: bookings carry their auto-search rule id.
            Check(Same(RecordingDestinations.Route(dirA, "関係ない番組", "rule-1"), dirC), "rule filter routes to the matching row");
            Check(Same(RecordingDestinations.Route(dirA, "関係ない番組", "other-rule"), dirA), "unknown rule id does not match");
            // No match: largest free space; all rows share one drive here,
            // so the tie keeps row 1.
            Check(Same(RecordingDestinations.Route(dirA, "関係ない番組"), dirA), "no match falls back to row 1 on a free-space tie");
            // An explicitly chosen folder is never rerouted.
            Check(Same(RecordingDestinations.Route(dirC, "今夜のニュース特集"), dirC), "explicit folder is respected");

            // A matching row below its threshold is skipped.
            RecordingDestinations.Save([
                new(dirA, new([], [], 0)),
                new(dirB, new([], ["ニュース"], 1_000_000)),
            ]);
            Check(Same(RecordingDestinations.Route(dirA, "今夜のニュース特集"), dirA), "below-threshold match is skipped");

            // Migration from the pre-0.1.14 Hermes format: primary first,
            // then the old extras with their words and thresholds.
            string legacy = "[{\"Folder\":" + System.Text.Json.JsonSerializer.Serialize(dirB) + ",\"Filters\":[\"映画\"],\"MinFreeGB\":5}]";
            File.WriteAllText(RecordingDestinations.StorePath, legacy);
            var migrated = RecordingDestinations.Load();
            Check(migrated.Count == 2 && Same(migrated[0].Path, dirA) && Same(migrated[1].Path, dirB) && migrated[1].Filter.Words.Contains("映画") && migrated[1].Filter.MinFreeGB == 5, "legacy store migrates with the primary first");
            Check(File.ReadAllText(RecordingDestinations.StorePath).Contains("\"path\""), "migration rewrites the store in the new format");

            Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "work"));
            File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "work", "destination-test.txt"), "PASS ordered destinations, filters, migration, and routing");
            return 0;
        }
        catch (Exception e)
        {
            try { Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, "work")); File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "work", "destination-test.txt"), e.ToString()); } catch { }
            return 1;
        }
        finally
        {
            RecordingDestinations.TestHome = previous;
            try { Directory.Delete(root, true); } catch { }
        }
    }

    static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    static void Check(bool ok, string what) { if (!ok) throw new Exception("Check failed: " + what); }
}
