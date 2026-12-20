using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Characters
{
    /// <summary>Gameplay input only. Each owner must dispose its own lease on close or disable.</summary>
    public static class PlayerInputBlock
    {
        private static readonly HashSet<Lease> leases = new HashSet<Lease>();
        public static bool IsBlocked => leases.Count != 0;

        public static IDisposable Acquire()
        {
            var lease = new Lease();
            leases.Add(lease);
            if (leases.Count == 1)
            {
                PlayerInteraction.CancelPending();
                var player = PlayerCharacterCore.ActivePlayer;
                if (player) player.Motor.Halt();
            }
            return lease;
        }

        private sealed class Lease : IDisposable
        {
            public void Dispose() => leases.Remove(this);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => leases.Clear();
    }
}
