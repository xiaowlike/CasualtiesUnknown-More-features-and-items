using UnityEngine;
using Newtonsoft.Json.Linq;
using Random = UnityEngine.Random;

namespace UCContentPack.Behaviors
{
    internal enum RobotPhase { Patrol, Turning, Rest, Aim, Trigger, Jammed, Reload, Empty }

    internal sealed class MiniWarRobot : MonoBehaviour
    {
        private const float PatrolSeconds = 30f, RestSeconds = 5f, AimSeconds = 1.65f;
        private const float TurnSeconds = .58f, TriggerSeconds = .5f, UnjamSeconds = 1f, ReloadSeconds = 2f;
        internal RobotPhase Phase { get; private set; }
        internal int Facing { get; private set; } = -1;
        internal bool UsesBuckshot { get; private set; }
        internal int AmmoRemaining { get; private set; }
        internal Vector2 AimDirection { get; private set; } = Vector2.left;
        internal Vector2 LaserEnd { get; private set; }

        private WarRobotView view;
        private RobotWalker walker;
        private Body target;
        private Vector2 aimPoint, beamTarget;
        private Vector2 replicaAimFrom, replicaAimTo, replicaEndFrom, replicaEndTo;
        private float replicaBlendAge;
        private bool replicaReceived;
        private int lastReplicaSequence;
        private bool initialized, restAfterTurn;
        private float searchIn, patrolLeft, phaseAge, clock, sweepAngle, sweepRadius, stepIn;
        private int sweepDirection;
        private float lastTurn = float.NegativeInfinity, previousTurn = float.NegativeInfinity;
        private int jams;

        private void Awake()
        {
            if (!initialized && !NetSync.IsClient)
                RestoreLoadout(Random.Range(1, 6), Random.value < .5f, Random.value < .5f ? -1 : 1);
        }

        private void Start()
        {
            Prepare();
            Draw(0f);
        }

        private void Prepare()
        {
            if (walker != null) return;
            walker = new RobotWalker(GetComponent<Rigidbody2D>());
            view = GetComponent<WarRobotView>() ?? gameObject.AddComponent<WarRobotView>();
        }

        internal void RestoreLoadout(int rounds, bool buckshot, int facing)
        {
            AmmoRemaining = Mathf.Clamp(rounds, 0, 5);
            UsesBuckshot = buckshot;
            Facing = facing >= 0 ? 1 : -1;
            AimDirection = Vector2.right * Facing;
            patrolLeft = PatrolSeconds;
            jams = 0;
            initialized = true;
            SetPhase(AmmoRemaining == 0 ? RobotPhase.Empty : RobotPhase.Patrol);
        }

        internal bool AcceptReplicaSequence(int sequence)
        {
            if (sequence <= lastReplicaSequence) return false;
            lastReplicaSequence = sequence;
            return true;
        }

        internal void ApplyReplica(int phase, int facing, Vector2 aim, Vector2 end, int rounds, bool buckshot)
        {
            if (phase < 0 || phase > (int)RobotPhase.Empty) return;
            var next = (RobotPhase)phase;
            if (!replicaReceived || (LaserOn(next) && !LaserOn(Phase)))
            {
                AimDirection = aim;
                LaserEnd = end;
            }
            replicaAimFrom = AimDirection;
            replicaAimTo = aim;
            replicaEndFrom = LaserEnd;
            replicaEndTo = end;
            replicaBlendAge = 0f;
            replicaReceived = true;
            initialized = true;
            Phase = next;
            Facing = facing >= 0 ? 1 : -1;
            AmmoRemaining = Mathf.Clamp(rounds, 0, 5);
            UsesBuckshot = buckshot;
            Prepare();
        }

        private void AdvanceReplica(float dt)
        {
            replicaBlendAge = Mathf.Min(replicaBlendAge + dt, MiniRobotNetwork.PoseInterval);
            float t = replicaBlendAge / MiniRobotNetwork.PoseInterval;
            float from = Mathf.Atan2(replicaAimFrom.y, replicaAimFrom.x) * Mathf.Rad2Deg;
            float to = Mathf.Atan2(replicaAimTo.y, replicaAimTo.x) * Mathf.Rad2Deg;
            float pitch = Mathf.LerpAngle(from, to, t) * Mathf.Deg2Rad;
            AimDirection = new Vector2(Mathf.Cos(pitch), Mathf.Sin(pitch));
            LaserEnd = Vector2.Lerp(replicaEndFrom, replicaEndTo, t);
        }

        internal JObject SaveCycle() => new JObject {
            ["phase"] = (int)Phase, ["age"] = phaseAge, ["patrol"] = patrolLeft, ["patrolDuration"] = PatrolSeconds,
            ["jams"] = jams, ["restAfterTurn"] = restAfterTurn,
            ["sinceLastTurn"] = Mathf.Min(4f, clock - lastTurn),
            ["sincePreviousTurn"] = Mathf.Min(4f, clock - previousTurn)
        };

        internal void RestoreCycle(JObject state)
        {
            if (state == null || AmmoRemaining == 0) return;
            float previousDuration = state.Value<float?>("patrolDuration") ?? 15f;
            float elapsed = previousDuration - state.Value<float>("patrol");
            patrolLeft = Mathf.Clamp(PatrolSeconds - elapsed, 0f, PatrolSeconds);
            jams = Mathf.Clamp(state.Value<int>("jams"), 0, 2);
            restAfterTurn = state.Value<bool>("restAfterTurn");
            lastTurn = clock - state.Value<float>("sinceLastTurn");
            previousTurn = clock - state.Value<float>("sincePreviousTurn");
            var saved = (RobotPhase)state.Value<int>("phase");
            // Player bodies are recreated on load. Reacquire sight before aiming again.
            if (saved == RobotPhase.Reload || saved == RobotPhase.Rest || saved == RobotPhase.Turning)
            {
                SetPhase(saved);
                phaseAge = Mathf.Clamp(state.Value<float>("age"), 0f, RestSeconds);
            }
        }

        private void SetPhase(RobotPhase next)
        {
            Phase = next;
            phaseAge = 0f;
            if (next == RobotPhase.Rest || next == RobotPhase.Empty)
            {
                target = null;
                previousTurn = lastTurn = float.NegativeInfinity;
            }
        }

        private static bool LaserOn(RobotPhase phase)
            => phase == RobotPhase.Aim || phase == RobotPhase.Trigger || phase == RobotPhase.Jammed;

        private void FixedUpdate()
        {
            if (!initialized || NetSync.IsClient) return;
            replicaReceived = false;
            lastReplicaSequence = 0;
            Prepare();
            float dt = Time.fixedDeltaTime;
            Tick(dt);
            Draw(dt);
        }

        private void LateUpdate()
        {
            if (!replicaReceived || !NetSync.IsClient) return;
            AdvanceReplica(Time.unscaledDeltaTime);
            Draw(Time.deltaTime);
        }

        private void Draw(float dt)
        {
            bool laser = LaserOn(Phase);
            if (laser && !NetSync.IsClient)
            {
                // Apply this frame's pitch first. The beam, shot and yellow port all
                // use the same transforms as the pixels on screen.
                view.Pose(Facing, AimDirection, false, false, false, true, LaserEnd, 0f);
                Vector2 pivot = view.Pivot;
                LaserEnd = walker.LaserEnd(pivot, view.BarrelDirection,
                    Mathf.Max(0f, Vector2.Dot(beamTarget - pivot, view.BarrelDirection)));
            }
            view.Pose(Facing, AimDirection, Phase == RobotPhase.Patrol,
                Phase == RobotPhase.Rest || Phase == RobotPhase.Empty, Phase == RobotPhase.Reload,
                laser, LaserEnd, dt);
        }

        private void Tick(float dt)
        {
            phaseAge += dt;
            clock += dt;
            if (Phase != RobotPhase.Patrol) walker.Hold(dt);
            if (Phase == RobotPhase.Empty) return;
            if (Phase == RobotPhase.Rest)
            {
                if (phaseAge + .0001f >= RestSeconds)
                {
                    patrolLeft = PatrolSeconds;
                    SetPhase(RobotPhase.Patrol);
                }
                return;
            }
            Body previousTarget = target;
            if (HasVisibleTarget(dt))
            {
                patrolLeft = PatrolSeconds;
                restAfterTurn = false;
                if (previousTarget != target && LaserOn(Phase)) BeginAim();
            }
            else patrolLeft -= dt;
            // Finish an ongoing step or magazine cycle before lowering the turret.
            if (patrolLeft <= .001f && Phase != RobotPhase.Reload && !walker.Climbing)
            {
                SetPhase(RobotPhase.Rest);
                return;
            }
            switch (Phase)
            {
                case RobotPhase.Patrol:
                    if (target != null && !walker.Climbing) BeginAim();
                    else Patrol(dt);
                    break;
                case RobotPhase.Turning:
                    if (phaseAge + .0001f >= TurnSeconds)
                    {
                        if (target != null) BeginAim();
                        else SetPhase(restAfterTurn ? RobotPhase.Rest : RobotPhase.Patrol);
                    }
                    break;
                case RobotPhase.Reload:
                    if (phaseAge + .0001f >= ReloadSeconds)
                    {
                        RobotCombat.Reload(view.Pivot);
                        searchIn = 0f;
                        SetPhase(patrolLeft > 0f ? RobotPhase.Patrol : RobotPhase.Rest);
                    }
                    break;
                default:
                    TrackTarget(dt);
                    break;
            }
        }

        private bool HasVisibleTarget(float dt)
        {
            if (Phase == RobotPhase.Turning)
            {
                if (RobotCombat.Visible(target, view.Pivot, Facing, out aimPoint)) return true;
                target = null;
                return false;
            }
            if (RobotCombat.Visible(target, view.Pivot, Facing, out aimPoint)) return true;
            if (RobotCombat.Visible(target, view.Pivot, -Facing, out aimPoint))
            {
                if (Phase != RobotPhase.Reload && !walker.Climbing)
                {
                    Facing = -Facing;
                    AimDirection = Vector2.right * Facing;
                    SetPhase(RobotPhase.Turning);
                }
                return true;
            }
            bool justLost = target != null;
            target = null;
            searchIn -= dt;
            if (searchIn > 0f && !justLost && patrolLeft > dt) return false;
            searchIn = .14f;
            return RobotCombat.TryTarget(view.Pivot, Facing, out target, out aimPoint);
        }

        private void Patrol(float dt)
        {
            AimDirection = Vector2.right * Facing;
            if (walker.Patrol(Facing, dt))
            {
                if (walker.Moving && (stepIn -= dt) <= 0f)
                {
                    RobotCombat.Step(transform.position);
                    stepIn = .33f;
                }
                return;
            }
            restAfterTurn = target == null && clock - previousTurn <= 3.0001f;
            previousTurn = lastTurn;
            lastTurn = clock;
            Facing = -Facing;
            AimDirection = Vector2.right * Facing;
            SetPhase(RobotPhase.Turning);
        }

        private void BeginAim()
        {
            sweepAngle = Random.Range(0f, Mathf.PI * 2f);
            sweepDirection = Random.value < .5f ? -1 : 1;
            sweepRadius = Mathf.Clamp(Vector2.Distance(view.Pivot, aimPoint) * .28f, 2.25f, 6f);
            SetPhase(RobotPhase.Aim);
            beamTarget = SweepPoint();
            if ((beamTarget - aimPoint).sqrMagnitude < 2.25f)
            {
                sweepAngle = Mathf.Sin(sweepAngle) < 0f ? -Mathf.PI * .5f : Mathf.PI * .5f;
                beamTarget = SweepPoint();
            }
            AimDirection = (beamTarget - view.Pivot).normalized;
        }

        private Vector2 SweepPoint()
        {
            float progress = Mathf.Clamp01(phaseAge / AimSeconds);
            float radius = (1f - Mathf.SmoothStep(0f, 1f, progress)) * sweepRadius;
            float angle = sweepAngle + sweepDirection * (11f * progress + .5f * Mathf.Sin(13f * progress));
            Vector2 offset = radius * new Vector2(Mathf.Cos(angle), .85f * Mathf.Sin(angle));
            float forward = (aimPoint.x - view.Pivot.x) * Facing;
            // Reflect at the front boundary so the sweep cannot pass through the chassis.
            float sweepForward = Mathf.Max(.001f, Mathf.Abs(forward + offset.x * Facing));
            return aimPoint + new Vector2((sweepForward - forward) * Facing, offset.y);
        }

        private void TrackTarget(float dt)
        {
            if (target == null)
            {
                searchIn = 0f;
                SetPhase(RobotPhase.Patrol);
                return;
            }
            if (Phase == RobotPhase.Aim)
            {
                beamTarget = SweepPoint();
                Vector2 toPoint = beamTarget - view.Pivot;
                float desired = Mathf.Atan2(toPoint.y, toPoint.x) * Mathf.Rad2Deg;
                float current = Mathf.Atan2(AimDirection.y, AimDirection.x) * Mathf.Rad2Deg;
                float angle = Mathf.MoveTowardsAngle(current, desired, 68f * dt) * Mathf.Deg2Rad;
                AimDirection = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                Vector2 exact = (aimPoint - view.Pivot).normalized;
                if (phaseAge + .0001f >= AimSeconds && Vector2.Angle(AimDirection, exact) < 1.5f)
                    WarnBeforeShot();
                return;
            }
            float wait = Phase == RobotPhase.Jammed ? UnjamSeconds : TriggerSeconds;
            if (phaseAge + .0001f < wait) return;
            if (Phase == RobotPhase.Jammed)
            {
                WarnBeforeShot();
                return;
            }
            view.Pose(Facing, AimDirection, false, false, false, true, LaserEnd, 0f);
            Vector2 muzzle = view.Muzzle;
            // A player can overlap the long pixel barrel. In that case begin the
            // hit test at the breech so the muzzle cannot pass through the target.
            bool insideBarrel = Vector2.Dot(beamTarget - muzzle, view.BarrelDirection) <= 0f;
            if ((walker.LaserEnd(view.Pivot, view.BarrelDirection, Vector2.Distance(view.Pivot, muzzle)) - muzzle).sqrMagnitude > .001f)
            {
                target = null;
                SetPhase(RobotPhase.Patrol);
                return;
            }
            if (ShouldJam(jams, Random.value))
            {
                jams++;
                RobotCombat.Jam(muzzle);
                SetPhase(RobotPhase.Jammed);
                return;
            }
            jams = 0;
            AmmoRemaining--;
            SetPhase(AmmoRemaining == 0 ? RobotPhase.Empty : RobotPhase.Reload);
            RobotCombat.Fire(transform, muzzle, view.BarrelDirection, view.EjectionPort, UsesBuckshot,
                insideBarrel ? view.Pivot : muzzle);
        }

        private void WarnBeforeShot()
        {
            SetPhase(RobotPhase.Trigger);
            RobotCombat.Warn(view.Pivot);
        }

        private static bool ShouldJam(int previous, float roll)
            => previous == 0 ? roll < .25f : previous == 1 && roll < .15f;
    }
}
