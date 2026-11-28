using System.Collections.Generic;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    // Root coordinates are the centre of the feet. A native terrain cell is one unit.
    internal sealed class RobotWalker
    {
        private static readonly float HalfWidth = MiniRobotWorld.HitSize.x * .5f;
        private static readonly float Height = MiniRobotWorld.HitSize.y;
        private const float Skin = .025f;
        private const float Speed = 1.55f;
        private readonly Rigidbody2D body;
        private readonly ContactFilter2D terrain;
        private readonly List<RaycastHit2D> hits = new List<RaycastHit2D>(8);
        private readonly List<Collider2D> overlaps = new List<Collider2D>(4);
        private bool climbing;
        private Vector2 crest;
        private Vector2 bridgeEnd;
        private float fallSpeed;
        internal bool Climbing => climbing;
        internal bool Moving { get; private set; }

        internal RobotWalker(Rigidbody2D body)
        {
            this.body = body;
            terrain = new ContactFilter2D { useTriggers = false };
            terrain.SetLayerMask(LayerMask.GetMask("Ground", "Building"));
        }

        private bool Wall(Vector2 start, Vector2 direction, float distance, out RaycastHit2D nearest)
        {
            nearest = default;
            Physics2D.Raycast(start, direction, terrain, hits, distance);
            foreach (var hit in hits)
            {
                if (hit.rigidbody == body) continue;
                nearest = hit;
                return true;
            }
            return false;
        }

        internal Vector2 LaserEnd(Vector2 muzzle, Vector2 direction, float distance)
            => Wall(muzzle, direction, distance, out var hit) ? hit.point : muzzle + direction * distance;

        private bool BodyClear(Vector2 from, Vector2 to)
        {
            Vector2 delta = to - from;
            if (delta.sqrMagnitude < 1e-9f) return true;
            Physics2D.BoxCast(from + Vector2.up * (Height * .5f), new Vector2(2f * (HalfWidth - Skin), Height - 2f * Skin),
                0f, delta.normalized, terrain, hits, delta.magnitude);
            foreach (var hit in hits)
                if (hit.rigidbody != body) return false;
            return true;
        }

        // The hull is wider than two cells. Keep sample spacing below one cell
        // so an isolated tile cannot slip between the probes.
        private bool Support(Vector2 feet, float reach, out float floor, float inset = Skin * .5f)
        {
            floor = float.NegativeInfinity;
            for (int foot = -2; foot <= 2; foot++)
            {
                // Support must reach past the inset sweep box. Otherwise a trailing corner
                // can still overlap the step when the walker starts falling off it.
                Vector2 start = feet + new Vector2(foot * .5f * (HalfWidth - inset), Skin * 2f);
                Physics2D.Raycast(start, Vector2.down, terrain, hits, reach + Skin * 2f);
                foreach (var hit in hits)
                {
                    if (hit.rigidbody == body || hit.distance <= 0f || hit.normal.y < .55f) continue;
                    floor = Mathf.Max(floor, hit.point.y);
                    break;
                }
            }
            return !float.IsNegativeInfinity(floor);
        }

        internal void Hold(float dt)
        {
            if (!climbing) Settle(dt);
        }

        private bool Settle(float dt)
        {
            Vector2 p = body.position;
            float step = Mathf.Min(14f, fallSpeed + 16f * dt) * dt;
            if (Support(p, Mathf.Max(.07f, step + Skin), out float floor))
            {
                fallSpeed = 0f;
                if (Mathf.Abs(floor - p.y) > .001f) body.position = new Vector2(p.x, floor);
                return true;
            }
            fallSpeed = Mathf.Min(14f, fallSpeed + 16f * dt);
            body.MovePosition(p + Vector2.down * step);
            return false;
        }

        // Returns false for an impassable wall or ledge. MovePosition also gives the
        // native hit collider and any attached building the same continuous motion.
        internal bool Patrol(int facing, float dt)
        {
            Moving = false;
            Vector2 p = body.position;
            Vector2 forward = Vector2.right * facing;
            if (climbing) return AdvanceClimb(p, dt);
            if (!Settle(dt)) return true;
            p = body.position;

            // Begin the incline before the hull reaches the vertical riser. By the time
            // its leading edge reaches the face it has already cleared the top corner.
            const float approach = 1.02f;
            Vector2 toe = p + forward * (HalfWidth - Skin) + Vector2.up * .13f;
            if (Wall(toe, forward, approach + Skin, out var face) && face.normal.y < .6f)
            {
                Vector2 sample = new Vector2(face.point.x + facing * .07f, p.y + 1.13f);
                bool hasTop = Wall(sample, Vector2.down, 1.15f, out var top);
                float rise = top.point.y - p.y;
                if (hasTop && top.distance > Skin && top.normal.y >= .6f && rise > .07f && rise <= 1.04f)
                {
                    float ascent = Mathf.Max(0f, (face.point.x - p.x) * facing - HalfWidth - Skin);
                    Vector2 summit = new Vector2(p.x + facing * ascent, top.point.y + Skin);
                    Vector2 landing = new Vector2(face.point.x + facing * .10f, summit.y);
                    if (BodyClear(p, summit) && BodyClear(summit, landing))
                    {
                        crest = summit;
                        bridgeEnd = landing;
                        climbing = true;
                        return AdvanceClimb(p, dt);
                    }
                }
                // Approach a tall wall before turning. Nearby obstacles are never
                // interpreted as an opportunity to jump onto a second block.
                if (face.distance <= .09f + Speed * dt) return RecoverEmbeddedStep(p);
            }

            Vector2 next = p + forward * (Speed * dt);
            if (!BodyClear(p, next)) return RecoverEmbeddedStep(p);
            if (!Support(next + forward * HalfWidth, 1.08f, out _)) return false;
            body.MovePosition(next);
            Moving = true;
            return true;
        }

        private bool RecoverEmbeddedStep(Vector2 feet)
        {
            // Older saves may already have the chassis sunk through the top of a tile.
            Vector2 above = feet + Vector2.up * 1.1f;
            if (!Support(above, 1.1f, out float top, Skin * 3f) ||
                top - feet.y <= .07f || top - feet.y > 1.04f) return false;
            Vector2 standing = new Vector2(feet.x, top + Skin);
            Physics2D.OverlapBox(standing + Vector2.up * (Height * .5f),
                new Vector2(2f * (HalfWidth - Skin), Height - 2f * Skin), 0f, terrain, overlaps);
            foreach (var overlap in overlaps)
                if (overlap.attachedRigidbody != body) return false;
            body.position = standing;
            return true;
        }

        private bool AdvanceClimb(Vector2 p, float dt)
        {
            // After climbing the diagonal, cross far enough for a foot to stand on top.
            Vector2 next = Vector2.MoveTowards(p, crest, Speed * dt);
            if (!BodyClear(p, next)) { climbing = false; return false; }
            body.MovePosition(next);
            Moving = true;
            if ((next - crest).sqrMagnitude < .000001f)
            {
                if ((crest - bridgeEnd).sqrMagnitude > .000001f) crest = bridgeEnd;
                else climbing = false;
            }
            return true;
        }
    }
}
