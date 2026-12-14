#if DEBUG
using Il2CppFishNet;

namespace MapExpansions.Debug
{
    /// <summary>
    /// MX_JOIN_STALL=seconds in a client's environment blocks its main thread once, when the host's snapshot asks for the
    /// first built world state. A large mod list does the same while the game's onPreLoad handlers register items, and
    /// the client cannot send word to the host meanwhile. Check: Tests/join-window.py --stall.
    /// </summary>
    internal static class JoinStall
    {
        private static readonly double Seconds =
            double.TryParse(Environment.GetEnvironmentVariable("MX_JOIN_STALL"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double s) ? s : 0;
        private static bool _done;

        internal static void Before(string stateId)
        {
            if (Seconds <= 0 || _done || string.IsNullOrEmpty(stateId) || InstanceFinder.IsServer || !InstanceFinder.IsClient) return;
            _done = true;
            Core.Log.Msg($"join stall: MX_JOIN_STALL blocks the main thread {Seconds:0} s before state '{stateId}' is applied");
            System.Threading.Thread.Sleep(TimeSpan.FromSeconds(Seconds));
            Core.Log.Msg("join stall: main thread runs again");
        }
    }
}
#endif
