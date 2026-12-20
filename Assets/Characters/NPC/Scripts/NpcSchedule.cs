using System;
using System.Collections.Generic;
using UnityEngine;

namespace TidalResonance.Characters
{
    [DisallowMultipleComponent, RequireComponent(typeof(NpcMotor))]
    public sealed class NpcSchedule : MonoBehaviour
    {
        [SerializeField] private NpcEventData[] defaults = Array.Empty<NpcEventData>();
        [SerializeField, Min(0)] private int leadSeconds = 600;
        [SerializeField, Min(.01f)] private float tolerance = .12f;
        [SerializeField, Min(0)] private float idleRadius;
        [SerializeField] private bool trace;

        private sealed class Job
        {
            public NpcEvent data;
            public NpcEventSource source;
            public int action;
            public bool entered;
            public bool HigherThan(Job other)
            {
                bool replay = source == NpcEventSource.Replay;
                if (replay != (other.source == NpcEventSource.Replay)) return replay;
                return data.priority > other.data.priority;
            }
        }

        private readonly List<Job> pending = new List<Job>();
        private readonly HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        private NpcMotor motor;
        private Vector2 spawn, wanderGoal;
        private Job current, next;
        private float replan, wanderTimer, lastRate, routeTimer, travelSpeed;
        private int wanderIndex;
        private bool dirty, initialized;
        private GameClock clock;

        public NpcCharacterCore Core { get; private set; }
        public string CurrentId => current?.data.id;
        public string NextId => next?.data.id;
        public double Departure { get; private set; }
        public int PendingCount => pending.Count;
        public event Action<string, bool> Finished;
        public event Action<string, NpcAction, bool> ActionResolved;
        public static event Action<NpcCharacterCore, string> WorldEvent;
        internal static void PublishWorldEvent(NpcCharacterCore actor, string id) =>
            WorldEvent?.Invoke(actor, id);

        private static readonly List<NpcSchedule> Active = new List<NpcSchedule>();
        private static readonly List<NpcSchedule> Batch = new List<NpcSchedule>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRegistry()
        {
            Active.Clear();
            Batch.Clear();
            WorldEvent = null;
        }

        private void OnEnable() => Bind();

        // A required component can be enabled before the core that requested it.
        // Bind from either side and keep day resets connected during player control.
        internal void Bind()
        {
            if (!initialized)
            {
                Core = GetComponent<NpcCharacterCore>();
                if (!Core) return;
                motor = Core.Motor;
                spawn = transform.position;
                initialized = true;
                LoadDefaults();
            }

            BindClock(GameClock.Instance);
            if (!isActiveAndEnabled || Active.Contains(this)) return;
            if (Active.Count == 0) GameClock.Stepped += TickAll;
            Active.Add(this);
            Active.Sort((a,b) => string.CompareOrdinal(a.Core.CharacterId, b.Core.CharacterId));
            dirty = true;
        }

        private void BindClock(GameClock time)
        {
            if (clock == time) return;
            if (clock) clock.DayRestarted -= LoadDefaults;
            clock = time;
            if (clock) clock.DayRestarted += LoadDefaults;
        }

        private void OnDisable()
        {
            Active.Remove(this);
            if (Active.Count == 0) GameClock.Stepped -= TickAll;
            if (motor) motor.Stop();
            // Control handoff cancels active work. Never replay actions missed under player control.
            current = next = null;
            Departure = double.PositiveInfinity;
        }

        private void OnDestroy()
        {
            if (clock) clock.DayRestarted -= LoadDefaults;
        }

        private static void TickAll(GameClock time, double previous, float dt)
        {
            // Callbacks may disable another actor or enqueue work.
            Batch.Clear();
            Batch.AddRange(Active);
            foreach (var actor in Batch)
            {
                if (!actor || !actor.isActiveAndEnabled) continue;
                try { actor.Tick(time, previous, dt); }
                catch (Exception ex) { actor.motor.Stop(); Debug.LogException(ex, actor); }
            }
            Batch.Clear();
        }

        private void LoadDefaults()
        {
            current = next = null;
            pending.Clear();
            ids.Clear();
            Departure = double.PositiveInfinity;
            wanderIndex = 0;
            wanderTimer = 0;
            dirty = true;
            if (motor) motor.Stop();
            foreach (var preset in defaults)
                if (!preset || !TryInject(preset.definition, NpcEventSource.Default))
                    Debug.LogWarning($"[{Core.CharacterId}] Invalid or duplicate preset: {preset}", this);
        }

        public bool TryInject(NpcEvent definition, NpcEventSource source = NpcEventSource.External)
        {
            if (!initialized) Bind();
            if (!initialized) return false;
            var copy = definition?.Snapshot(spawn);
            if (copy == null || !ids.Add(copy.id)) return false;
            pending.Add(new Job { data = copy, source = source });
            SortPending();
            dirty = true;
            return true;
        }

        private void SortPending()
        {
            pending.Sort((a,b) =>
            {
                int order = a.data.start.CompareTo(b.data.start);
                if (order != 0) return order;
                if (a.HigherThan(b)) return -1;
                if (b.HigherThan(a)) return 1;
                return string.CompareOrdinal(a.data.id, b.data.id);
            });
        }

        private double Travel(Vector2 from, Job job, float speed)
        {
            float distance = motor.Distance(from, job.data.position, tolerance);
            if (distance == 0) return 0;
            return Math.Max(0, distance - tolerance) * clock.Rate / Math.Max(.001f, speed);
        }

        private bool Reachable(Vector2 from, double at, Job job) =>
            at + Travel(from, job, motor.MaxSpeed) <= job.data.start;

        private bool Conflicts(Job candidate, Vector2 from, double at)
        {
            foreach (var higher in pending)
            {
                if (!higher.HigherThan(candidate) || !Reachable(from, at, higher)) continue;
                if (!Reachable(candidate.data.position, candidate.data.End, higher)) return true;
            }
            return false;
        }

        private void Plan(double now)
        {
            dirty = false;
            lastRate = clock.Rate;
            if (current != null && !current.entered && Conflicts(current, motor.Position, now))
            {
                // An injected urgent appointment may displace travel, but never an entered event.
                var interrupted = current;
                current = null;
                pending.Add(interrupted);
                SortPending();
                motor.Stop();
            }
            Vector2 from = current == null ? motor.Position : current.data.position;
            double at = current == null ? now : current.data.End;
            next = null;
            Departure = double.PositiveInfinity;
            foreach (var job in pending)
            {
                if (!Reachable(from, at, job) || Conflicts(job, from, at)) continue;
                next = job;
                Departure = job.data.start - Travel(from, job, motor.Speed) - leadSeconds;
                break;
            }
            replan = next == null ? 5 : 1;
        }

        private void Tick(GameClock time, double previous, float dt)
        {
            BindClock(time);
            if (dt <= 0 || !Core.isActiveAndEnabled || Core.IsPlayerControlled)
            {
                motor.Stop();
                return;
            }

            double now = clock.Seconds;
            if (lastRate != time.Rate) routeTimer = 0;
            replan -= dt;
            routeTimer -= dt;
            // Bound same-tick work even if a callback keeps injecting instant events.
            int budget = pending.Count + 2;
            while (budget-- > 0 && isActiveAndEnabled)
            {
                if (dirty || replan <= 0 || lastRate != clock.Rate ||
                    (pending.Count > 0 && pending[0].data.start <= now))
                    Plan(previous);

                if (current == null && next != null && now >= Departure)
                {
                    current = next;
                    pending.Remove(current);
                    next = null;
                    routeTimer = 0;
                    wanderTimer = 0;
                    Plan(previous);
                }

                if (current == null) break;
                var job = current;
                var data = job.data;
                float gap = Vector2.Distance(motor.Position, data.position);
                if (!job.entered && gap > tolerance)
                {
                    if (now >= data.start) { Finish(false, "late"); continue; }
                    if (routeTimer <= 0)
                    {
                        float length = motor.Distance(motor.Position, data.position, tolerance);
                        if (float.IsInfinity(length)) { Finish(false, "no path"); continue; }
                        travelSpeed = Mathf.Clamp(length * clock.Rate / (float)(data.start - now),
                            motor.Speed, motor.MaxSpeed);
                        routeTimer = .25f;
                    }
                    if (!motor.Move(data.position, travelSpeed, tolerance, dt))
                    {
                        Finish(false, "route blocked");
                        continue;
                    }
                    break;
                }

                if (now < data.start) { motor.Stop(); break; }
                job.entered = true;
                while (job.action < data.actions.Length && data.start + data.actions[job.action].offset <= now)
                {
                    Resolve(data, data.actions[job.action++]);
                    if (current != job || !isActiveAndEnabled) return;
                }
                if (now >= data.End) { Finish(true, "complete"); continue; }
                Wait(data.position, data.wait == NpcWait.Wander ? data.wanderRadius : 0, dt);
                break;
            }

            while (pending.Count > 0 && pending[0].data.start <= now)
            {
                var missed = pending[0];
                pending.RemoveAt(0);
                if (next == missed) next = null;
                dirty = true;
                Report(missed, false, "conflict or unreachable");
            }
            if (now >= clock.MaxTime)
            {
                next = null;
                Departure = double.PositiveInfinity;
                if (current != null) Finish(false, "day ended");
                motor.Stop();
            }
            // An empty schedule must leave direct SetNpcMovement commands alone.
            else if (current == null && (pending.Count > 0 || idleRadius > 0))
                Wait(spawn, idleRadius, dt);
        }

        private void Wait(Vector2 center, float radius, float dt)
        {
            if (radius <= 0)
            {
                if (current != null && Vector2.Distance(motor.Position, center) > tolerance)
                    motor.Move(center, motor.Speed, tolerance, dt);
                else motor.Stop();
                return;
            }
            wanderTimer -= dt;
            if (wanderTimer <= 0)
            {
                float angle = ++wanderIndex * 2.399963f;
                wanderGoal = center + radius * new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                wanderTimer = 2;
            }
            motor.Move(wanderGoal, motor.Speed * .5f, tolerance, dt);
        }

        private void Resolve(NpcEvent data, NpcAction action)
        {
            bool ok = false;
            try
            {
                if (action.kind == NpcActionKind.Interact)
                    ok = Core.TryInteract(action);
                else
                {
                    PublishWorldEvent(Core, action.targetId);
                    ok = true;
                }
            }
            catch (Exception e) { Debug.LogException(e, this); }
            if (!ok || trace)
                Debug.Log($"[{clock.CurrentTime}] {Core.CharacterId}/{data.id} {action.kind} {action.targetId} " +
                    (ok ? "OK" : "failed: unavailable or out of range"), this);
            ActionResolved?.Invoke(data.id, action, ok);
        }

        private void Finish(bool success, string reason)
        {
            var job = current;
            current = null;
            wanderTimer = 0;
            dirty = true;
            motor.Stop();
            Report(job, success, reason);
        }

        private void Report(Job job, bool success, string reason)
        {
            if (!success || trace)
                Debug.Log($"[{clock.CurrentTime}] {Core.CharacterId}/{job.data.id} {reason}", this);
            Finished?.Invoke(job.data.id, success);
        }
    }
}
