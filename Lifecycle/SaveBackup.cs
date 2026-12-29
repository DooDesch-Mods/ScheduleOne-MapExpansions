using System.Security.Cryptography;
using System.Text.Json;
using MelonLoader.Utils;

namespace MapExpansions.Lifecycle
{
    /// <summary>
    /// A full copy of a save folder whose load left items out, and a note that this save has one. Both live under
    /// UserData, so a copy never shows up as a save and the note is there after a restart.
    /// </summary>
    internal static class SaveBackup
    {
        private static string Root => Path.Combine(MelonEnvironment.UserDataDirectory, "MapExpansions", "SaveBackups");

        private sealed class Note
        {
            public string Save { get; set; }
            public string Backup { get; set; }
            /// <summary>Relative path to SHA-256, for every file of the copy.</summary>
            public Dictionary<string, string> Files { get; set; }
            public List<Guid> Missing { get; set; }
        }

        /// <summary>
        /// The folder of an intact earlier copy of this save that was made with all of these items missing, or null.
        /// </summary>
        internal static string Covering(string save, IReadOnlyCollection<Guid> missing)
        {
            var note = Read(save);
            if (note == null) return null;
            if (!missing.All(note.Missing.Contains))
            {
                Core.Log.Msg($"saved items: other items are missing than at the backup '{note.Backup}'");
                return null;
            }
            foreach (var file in note.Files)
            {
                string copy = Path.Combine(note.Backup, file.Key);
                if (File.Exists(copy) && Hash(copy) == file.Value) continue;
                Core.Log.Warning($"saved items: the earlier backup '{note.Backup}' is not complete any more ('{file.Key}')");
                return null;
            }
            if (missing.Count < note.Missing.Count)
            {
                // An item that is there again and goes missing later needs a copy of its own.
                note.Missing = missing.ToList();
                try { Write(save, note); }
                catch (Exception e) { Core.Log.Warning($"saved items: the note of the backup '{note.Backup}' is not updated: {e.Message}"); }
            }
            return note.Backup;
        }

        /// <summary>
        /// Copies the save folder to a new folder, compares every file and writes the note. Throws when any step fails.
        /// </summary>
        internal static string Create(string save, IReadOnlyCollection<Guid> missing)
        {
            save = Normalize(save);
            string stem = Path.Combine(Root, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{Path.GetFileName(save)}");
            string target = stem;
            for (int i = 2; Directory.Exists(target) || Directory.Exists(target + ".partial"); i++) target = $"{stem}_{i}";
            string partial = target + ".partial";

            var files = new Dictionary<string, string>();
            Directory.CreateDirectory(partial);
            foreach (var dir in Directory.GetDirectories(save, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(partial, Path.GetRelativePath(save, dir)));
            foreach (var file in Directory.GetFiles(save, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(save, file);
                string copy = Path.Combine(partial, relative);
                File.Copy(file, copy, false);
                files[relative] = Hash(file);
                if (Hash(copy) != files[relative]) throw new IOException($"the copy of '{relative}' differs from the save");
            }
            if (files.Count == 0) throw new IOException($"'{save}' has no files");
            Directory.Move(partial, target);
            Write(save, new Note { Save = save, Backup = target, Files = files, Missing = missing.ToList() });
            return target;
        }

        /// <summary>The save loads whole again: the next item that goes missing gets a new copy. The copies stay.</summary>
        internal static void Forget(string save)
        {
            string file = NoteFile(save);
            if (!File.Exists(file)) return;
            File.Delete(file);
            Core.Log.Msg("saved items: the save loads whole again, its backup note is removed; the backup stays");
        }

        private static Note Read(string save)
        {
            string file = NoteFile(save);
            if (!File.Exists(file)) return null;
            try
            {
                var note = JsonSerializer.Deserialize<Note>(File.ReadAllText(file));
                if (note?.Backup != null && note.Files is { Count: > 0 } && note.Missing != null) return note;
                Core.Log.Warning($"saved items: the backup note '{file}' is incomplete");
            }
            catch (Exception e) { Core.Log.Warning($"saved items: the backup note '{file}' cannot be read: {e.Message}"); }
            return null;
        }

        private static void Write(string save, Note note)
        {
            string file = NoteFile(save);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(note, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(file + ".tmp", file, true);
        }

        private static string Normalize(string save) =>
            Path.GetFullPath(save).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Save slots of different accounts share their folder names, so the whole path tells them apart.
        private static string NoteFile(string save)
        {
            save = Normalize(save);
            string id = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(save.ToUpperInvariant())))[..8];
            return Path.Combine(Root, $"{Path.GetFileName(save)}-{id}.json");
        }

        private static string Hash(string file)
        {
            using var stream = File.OpenRead(file);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream));
        }
    }
}
