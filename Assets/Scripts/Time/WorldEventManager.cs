using System;
using System.Collections.Generic;
using TidalResonance.Characters;
using UnityEngine;

namespace TidalResonance
{
    public enum WorldResult { Executed, ConditionFailed, ScheduleRejected }

    public readonly struct WorldRecord
    {
        public readonly string Id, ActorId;
        public readonly double Seconds;
        public readonly WorldResult Result;

        internal WorldRecord(string id, NpcCharacterCore actor, double seconds, WorldResult result)
        {
            Id = id;
            ActorId = actor ? actor.CharacterId : null;
            Seconds = seconds;
            Result = result;
        }
    }

    // One instance per authoritative clock. All runtime state belongs to the current day.
    public sealed class WorldEventManager
    {
        public static WorldEventManager Instance => GameClock.Instance ? GameClock.Instance.Events : null;
        public event Action<WorldRecord> Resolved;
        public event Action<string, bool> FlagChanged;
        public event Action Reset;
        public IReadOnlyList<WorldRecord> History { get; }

        public IEnumerable<string> ActiveFlags => flags;

        readonly GameClock clock;
        readonly List<WorldRecord> history = new();
        readonly HashSet<string> flags = new(), executed = new();
        readonly HashSet<string> initialFlags = new();
        readonly List<WorldRule> timed = new();
        readonly Dictionary<(WorldTrigger, string), List<WorldRule>> listeners = new();
        readonly Queue<(WorldTrigger kind, string key, NpcCharacterCore actor)> pending = new();
        int cursor, generation;
        bool draining;

        internal WorldEventManager(GameClock owner, WorldEventTable table)
        {
            clock = owner;
            History = history.AsReadOnly();
            var ids = new HashSet<string>();
            if (!table) Debug.LogWarning("Missing Resources/WorldEvents.asset");
            else foreach (var rule in table.rules ?? Array.Empty<WorldRule>())
            {
                if (rule == null || string.IsNullOrWhiteSpace(rule.id) ||
                    rule.requireAll == null || rule.requireNone == null || rule.setFlags == null || rule.clearFlags == null ||
                    Array.Exists(rule.requireAll, string.IsNullOrWhiteSpace) ||
                    Array.Exists(rule.requireNone, string.IsNullOrWhiteSpace) ||
                    Array.Exists(rule.setFlags, string.IsNullOrWhiteSpace) ||
                    Array.Exists(rule.clearFlags, string.IsNullOrWhiteSpace) ||
                    (rule.trigger != WorldTrigger.Signal && !string.IsNullOrWhiteSpace(rule.actorId)) ||
                    (rule.trigger == WorldTrigger.Time
                        ? rule.second < 0 || rule.second > GameClock.DaySeconds
                        : string.IsNullOrWhiteSpace(rule.key)) ||
                    !ids.Add(rule.id))
                {
                    Debug.LogError("Invalid or duplicate world rule: " + rule?.id, table);
                    continue;
                }
                if (rule.trigger == WorldTrigger.Time)
                {
                    if (rule.second > clock.MaxTime || (rule.second < clock.MinTime && !rule.initializeFlags)) continue;
                    // Stable ordering for rules sharing the same timestamp.
                    int i = timed.FindIndex(r => r.second > rule.second);
                    timed.Insert(i < 0 ? timed.Count : i, rule);
                }
                else
                {
                    var key = (rule.trigger, rule.key);
                    if (!listeners.TryGetValue(key, out var group)) listeners.Add(key, group = new());
                    group.Add(rule);
                }
            }
            // Restore only persistent state, without replaying earlier gameplay actions.
            foreach (var rule in timed)
            {
                if (rule.second > clock.MinTime) break;
                if (!rule.initializeFlags || rule.requireAll.Length != 0 || rule.requireNone.Length != 0) continue;
                initialFlags.ExceptWith(rule.clearFlags);
                initialFlags.UnionWith(rule.setFlags);
            }
            timed.RemoveAll(r => r.second < clock.MinTime);
            flags.UnionWith(initialFlags);
            NpcSchedule.WorldEvent += OnSignal;
        }

        internal void Detach() => NpcSchedule.WorldEvent -= OnSignal;
        void OnSignal(NpcCharacterCore actor, string id) => Publish(id, actor);
        public bool HasFlag(string key) => flags.Contains(key);
        public bool HasExecuted(string id) => executed.Contains(id);

        internal void Restart()
        {
            generation++;
            cursor = 0;
            pending.Clear();
            history.Clear();
            executed.Clear();
            flags.Clear();
            flags.UnionWith(initialFlags);
            Notify(Reset, handler => handler());
        }

        internal void Advance()
        {
            int day = generation;
            while (day == generation && cursor < timed.Count && timed[cursor].second <= clock.Seconds)
            {
                var rule = timed[cursor++];
                // Finish effects and their follow-up signals before the next timestamp.
                draining = true;
                try { Resolve(rule, null); }
                finally { draining = false; }
                Drain();
            }
        }

        public void Publish(string signal, NpcCharacterCore actor = null)
        {
            if (string.IsNullOrWhiteSpace(signal)) return;
            pending.Enqueue((WorldTrigger.Signal, signal, actor));
            Drain();
        }

        public void SetFlag(string key, bool value = true)
        {
            if (string.IsNullOrWhiteSpace(key) || !(value ? flags.Add(key) : flags.Remove(key))) return;
            pending.Enqueue((WorldTrigger.FlagChanged, key, null));
            Drain();
        }

        // Breadth-first delivery avoids recursive chains mutating a half-applied rule.
        void Drain()
        {
            if (draining) return;
            draining = true;
            try
            {
                int budget = 1024;
                while (pending.Count > 0)
                {
                    if (--budget < 0)
                    {
                        pending.Clear();
                        Debug.LogError("World event chain exceeded 1024 steps. Check cyclic rules.");
                        break;
                    }
                    int day = generation;
                    var input = pending.Dequeue();
                    if (input.kind == WorldTrigger.FlagChanged)
                        Notify(FlagChanged, f => f(input.key, HasFlag(input.key)));
                    if (day != generation || !listeners.TryGetValue((input.kind, input.key), out var group)) continue;
                    foreach (var rule in group)
                    {
                        if (day != generation) break;
                        Resolve(rule, input.actor);
                    }
                }
            }
            finally { draining = false; }
        }

        void Resolve(WorldRule rule, NpcCharacterCore actor)
        {
            if (rule.oncePerDay && executed.Contains(rule.id)) return;
            if (!string.IsNullOrWhiteSpace(rule.actorId) && (!actor || actor.CharacterId != rule.actorId)) return;
            foreach (var key in rule.requireAll)
                if (!HasFlag(key)) { Report(rule, actor, WorldResult.ConditionFailed); return; }
            foreach (var key in rule.requireNone)
                if (HasFlag(key)) { Report(rule, actor, WorldResult.ConditionFailed); return; }

            if (rule.schedule)
            {
                var npc = actor;
                if (!string.IsNullOrWhiteSpace(rule.npcId)) NpcCharacterCore.TryGet(rule.npcId, out npc);
                if (!npc || !npc.TryInject(rule.schedule))
                {
                    Report(rule, actor, WorldResult.ScheduleRejected);
                    return;
                }
            }
            executed.Add(rule.id);
            foreach (var key in rule.clearFlags) SetFlag(key, false);
            foreach (var key in rule.setFlags) SetFlag(key);
            Publish(rule.emit, actor);
            Report(rule, actor, WorldResult.Executed);
        }

        void Report(WorldRule rule, NpcCharacterCore actor, WorldResult result)
        {
            var record = new WorldRecord(rule.id, actor, clock.Seconds, result);
            history.Add(record);
            Notify(Resolved, handler => handler(record));
        }

        void Notify<T>(T handlers, Action<T> invoke) where T : Delegate
        {
            if (handlers == null) return;
            int day = generation;
            foreach (T handler in handlers.GetInvocationList())
            {
                if (day != generation) break;
                try { invoke(handler); }
                catch (Exception error) { Debug.LogException(error); }
            }
        }
    }
}
