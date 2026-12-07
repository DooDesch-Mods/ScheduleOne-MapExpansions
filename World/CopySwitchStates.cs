using System.Reflection;
using HarmonyLib;
using MapExpansions.Source;
using Il2CppFishNet;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Misc;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.Property;

namespace MapExpansions.World
{
    /// <summary>
    /// Keeps the on/off state of copied wall switches. The game saves only the switches a property lists in its
    /// Switches, and a networked copy is spawned fresh with the prefab's state after every load and every world state
    /// change. The last state of each copied switch is kept here by expansion and copy id, written into the save folder
    /// next to the property files, and set again on the host once the copy stands.
    /// </summary>
    internal static class CopySwitchStates
    {
        private const string FileName = "MapExpansions.Switches.txt";

        private static readonly Dictionary<string, bool> States = new();
        /// <summary>Folder whose file was read into <see cref="States"/>; null until the first copied switch after a load.</summary>
        private static string _readFrom;

        private static string Key(string expansion, string copyId) => expansion + "\t" + copyId;

        /// <summary>The state a copied switch shows now; the next copy of the same switch takes it over.</summary>
        internal static void Note(string expansion, string copyId, bool on)
        {
            if (expansion == null || copyId == null) return;
            States[Key(expansion, copyId)] = on;
        }

        /// <summary>
        /// The host sets a copied switch to its kept state before it spawns the part. The switch's OnSpawnServer sends the
        /// state it has at that moment to every connection, the host's own client included, a tick later; a state set after
        /// the spawn is switched back by that message. Done locally, as the game's own property load does with its switches.
        /// </summary>
        internal static void BeforeSpawn(string key, string expansion, string copyId, ModularSwitch modular)
        {
            if (expansion == null || copyId == null)
            {
                Core.Log.Warning($"switches: networked part '{key}' has a wall switch but no expansion or copy id; it spawns {(modular.isOn ? "on" : "off")}");
                return;
            }
            ReadOnce();
            if (!States.TryGetValue(Key(expansion, copyId), out bool want))
            {
                Core.Log.Msg($"switches: '{key}': no kept state for '{copyId}', it spawns {(modular.isOn ? "on" : "off")}");
                return;
            }
            if (modular.isOn == want)
            {
                Core.Log.Msg($"switches: '{key}': '{copyId}' spawns {(want ? "on" : "off")} as kept");
                return;
            }
            if (want) modular.SwitchOn();
            else modular.SwitchOff();
            Core.Log.Msg($"switches: '{key}': '{copyId}' set {(want ? "on" : "off")} as kept before the spawn, now {(modular.isOn ? "on" : "off")}");
        }

        /// <summary>
        /// A copied switch that has just arrived. The host set its kept state before the spawn (<see cref="BeforeSpawn"/>);
        /// a host switch that still differs is clicked here, but the spawn message can switch that click back. Clients get
        /// the state from the host.
        /// </summary>
        internal static void Arrived(string name, string expansion, string copyId, ModularSwitch modular)
        {
            if (expansion == null || copyId == null || modular == null) return;
            ReadOnce();
            if (!States.TryGetValue(Key(expansion, copyId), out bool want))
            {
                Core.Log.Msg($"switches: {name}: no kept state for '{copyId}', it stays {(modular.isOn ? "on" : "off")}");
                return;
            }
            if (!InstanceFinder.IsServer)
            {
                Core.Log.Msg($"switches: {name}: '{copyId}' takes its state from the host");
                return;
            }
            if (modular.isOn == want)
            {
                Core.Log.Msg($"switches: {name}: '{copyId}' is {(want ? "on" : "off")} as kept");
                return;
            }
            modular.Interacted();
            Core.Log.Warning($"switches: {name}: '{copyId}' arrived {(want ? "off" : "on")} although it was set before the spawn; clicked {(want ? "on" : "off")} as kept, now {(modular.isOn ? "on" : "off")}; the spawn message may switch it back");
        }

        private static void ReadOnce()
        {
            var lm = Singleton<LoadManager>.Instance;
            string folder = lm != null ? lm.LoadedGameFolderPath : null;
            if (string.IsNullOrEmpty(folder) || folder == _readFrom) return;
            _readFrom = folder;
            States.Clear();
            string file = Path.Combine(folder, FileName);
            if (!File.Exists(file))
            {
                Core.Log.Msg($"switches: no '{FileName}' in '{folder}'; copied switches keep their prefab state");
                return;
            }
            try
            {
                int n = 0;
                foreach (var line in File.ReadAllLines(file))
                {
                    var cells = line.Split('\t');
                    if (cells.Length != 3 || (cells[2] != "on" && cells[2] != "off"))
                    {
                        if (line.Trim().Length > 0) Core.Log.Warning($"switches: '{file}': line '{line}' is not 'expansion<TAB>copy<TAB>on|off'; skipped");
                        continue;
                    }
                    States[Key(cells[0], cells[1])] = cells[2] == "on";
                    n++;
                }
                Core.Log.Msg($"switches: read {n} kept states from '{file}'");
            }
            catch (Exception e)
            {
                Core.Log.Error($"switches: could not read '{file}'; copied switches keep their prefab state: {e.Message}");
            }
        }

        /// <summary>
        /// Every load starts from the file of the save it loads, not from what the session before left, so a state that
        /// was switched but not saved does not come back.
        /// </summary>
        [HarmonyPatch]
        private static class ForgetOnLoad
        {
            private static MethodBase TargetMethod() => LoadTargets.StartGame();
            private static bool Prepare() => LoadTargets.StartGame() != null;

            private static void Prefix()
            {
                _readFrom = null;
                States.Clear();
            }
        }

        /// <summary>
        /// Written while the game saves its property files. The save deletes every file in the save folder that no
        /// saveable approved, so the file approves itself.
        /// </summary>
        [HarmonyPatch(typeof(PropertyManager), nameof(PropertyManager.WriteData))]
        private static class WriteWithProperties
        {
            private static void Postfix(string parentFolderPath)
            {
                string file = Path.Combine(parentFolderPath ?? "", FileName);
                try
                {
                    ReadOnce();
                    if (States.Count == 0)
                    {
                        if (File.Exists(file)) File.Delete(file);
                        Core.Log.Msg("switches: no copied switch to keep; nothing written");
                        return;
                    }
                    var lines = new List<string>();
                    foreach (var kv in States)
                        lines.Add(kv.Key + "\t" + (kv.Value ? "on" : "off"));
                    lines.Sort(StringComparer.Ordinal);
                    File.WriteAllLines(file, lines);
                    var save = Singleton<SaveManager>.Instance;
                    if (save == null || !NameCompat.Approve(save, FileName)) Core.Log.Warning($"switches: no save manager to approve '{FileName}'; the save may delete it");
                    Core.Log.Msg($"switches: kept {lines.Count} copied switch states in '{file}'");
                }
                catch (Exception e)
                {
                    Core.Log.Error($"switches: could not write '{file}'; copied switches lose their state on the next load: {e.Message}");
                }
            }
        }
    }
}
