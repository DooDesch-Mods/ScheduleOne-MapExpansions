using System.Reflection;
using DooDesch.Compat;
using HarmonyLib;
using Il2CppScheduleOne.Persistence;
using Il2CppScheduleOne.Persistence.Datas;

namespace MapExpansions.Source
{
    /// <summary>
    /// Holds back a save load or a join while the menu capture runs, and starts it once the capture is finished.
    /// A load that ran in parallel would switch scenes under the half-loaded source scene.
    /// </summary>
    internal static class LoadGate
    {
        private static Action _pending;

        public static bool Defer(string what, Action resume)
        {
            if (!SourceCapture.Busy) return false;
            if (_pending != null)
                Core.Log.Warning($"load gate: {what} replaces an earlier deferred load");
            _pending = resume;
            Core.Log.Msg($"load gate: {what} deferred until the capture is finished");
            return true;
        }

        public static void Release()
        {
            var next = _pending;
            _pending = null;
            if (next == null) return;
            Core.Log.Msg("load gate: starting the deferred load");
            try { next(); }
            catch (Exception e) { Core.Log.Error($"load gate: deferred load failed: {e}"); }
        }
    }

    /// <summary>
    /// The load manager's entry points differ between game versions: StartGame takes (info, allowLoadStacking,
    /// allowSaveBackup) on 0.4.7 and (info, useTugboat) on 0.4.8, and a client joins through LoadAsClient(steamId64) on
    /// 0.4.7 and JoinGame(joinCode) on 0.4.8. They are resolved by name at runtime so one DLL binds on both.
    /// </summary>
    internal static class LoadTargets
    {
        public static MethodBase StartGame() => Resolve(new[] { "StartGame" }, -1);

        public static MethodBase Join() => Resolve(new[] { "JoinGame", "LoadAsClient" }, 1);

        private static MethodBase Resolve(string[] names, int paramCount)
        {
            var m = GameCompat.FindMethod(typeof(LoadManager), names, paramCount);
            if (m == null)
                Core.Log.Warning($"load gate: LoadManager.{{{string.Join("|", names)}}} not found in this game build; the patch is not applied");
            return m;
        }

        /// <summary>
        /// Holds the call back while the capture runs; the deferred call repeats the original with the arguments it came
        /// with, whatever their number, so the same code serves both game versions.
        /// </summary>
        public static bool Hold(string what, LoadManager instance, MethodBase original, object[] args)
        {
            var copy = (object[])args.Clone();
            return LoadGate.Defer(what, () => original.Invoke(instance, copy));
        }
    }

    [HarmonyPatch]
    internal static class StartGamePatch
    {
        private static MethodBase TargetMethod() => LoadTargets.StartGame();
        private static bool Prepare() => LoadTargets.StartGame() != null;

        private static bool Prefix(LoadManager __instance, MethodBase __originalMethod, object[] __args)
        {
            return !LoadTargets.Hold("StartGame", __instance, __originalMethod, __args);
        }
    }

    [HarmonyPatch]
    internal static class LoadAsClientPatch
    {
        private static MethodBase TargetMethod() => LoadTargets.Join();
        private static bool Prepare() => LoadTargets.Join() != null;

        private static bool Prefix(LoadManager __instance, MethodBase __originalMethod, object[] __args)
        {
            return !LoadTargets.Hold("LoadAsClient", __instance, __originalMethod, __args);
        }
    }
}
