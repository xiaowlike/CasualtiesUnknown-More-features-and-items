using System.Collections.Generic;
using UnityEngine;

namespace UCContentPack.Behaviors
{
    internal sealed class ToolTetherPath
    {
        private const float Radius = 0.09f;
        private const float CornerOffset = 0.21f;
        private const float Skin = 0.015f;
        private const float BlockedRetry = 0.08f;
        private const int MaxNodes = 96;
        private const int MaxObstacles = 10;
        private const int CornersPerCollider = 30;
        private const float BendLossAtRightAngle = 0.05f;
        private const float MinimumBendTransmission = 0.78f;
        private static readonly int Ground = LayerMask.NameToLayer("Ground");
        private static readonly int Building = LayerMask.NameToLayer("Building");
        private static readonly ContactFilter2D Solids = MakeFilter();

        private readonly List<Corner> wraps = new();
        private readonly List<Corner> previousRoute = new();
        private readonly List<Vector2> points = new();
        private readonly List<RaycastHit2D> hits = new();
        private readonly List<ContactPoint2D> contacts = new();
        private readonly List<Collider2D> overlaps = new();
        private readonly List<Collider2D> cargoColliders = new();
        private readonly List<Collider2D> obstacles = new();
        private readonly List<Corner> nodes = new(MaxNodes);
        private readonly List<Corner> detour = new();
        private readonly float[] costs = new float[MaxNodes];
        private readonly int[] from = new int[MaxNodes];
        private readonly bool[] visited = new bool[MaxNodes];
        private readonly PhysicsShapeGroup2D shapeGroup = new();
        private readonly HashSet<Vector2> uniqueVertices = new();
        private readonly List<(Vector2 point, float offset)> vertices = new();
        private Corner nearPin;
        private Corner farPin;
        private float blockedLength;
        private float previousLength;
        private float retryAt;
        private bool pinned;
        private Vector2 waistWithinLimit;
        private float rememberedLimit;

        private readonly struct Corner
        {
            internal readonly Collider2D Surface;
            private readonly Vector2 local;

            internal Corner(Vector2 point, Collider2D surface = null)
            {
                Surface = surface;
                local = surface != null ? (Vector2)surface.transform.InverseTransformPoint(point) : point;
            }

            internal Vector2 Point => Surface != null ? (Vector2)Surface.transform.TransformPoint(local) : local;
        }

        internal IReadOnlyList<Vector2> Points => points;
        internal float Length { get; private set; }
        internal bool Split { get; private set; }
        internal float BendTransmission { get; private set; } = 1f;
        internal float CargoLoad { get; set; }

        private static ContactFilter2D MakeFilter()
        {
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(LayerMask.GetMask("Ground", "Building", "Default", "Descriptor"));
            return filter;
        }

        private static bool IsSolid(Collider2D collider) =>
            collider != null && collider.isActiveAndEnabled && !collider.isTrigger &&
            (collider.gameObject.layer == Ground || collider.gameObject.layer == Building ||
                collider.CompareTag("BlockGround")) && collider.GetComponentInParent<Item>() == null;

        internal void Clear()
        {
            wraps.Clear();
            previousRoute.Clear();
            points.Clear();
            Length = previousLength = retryAt = 0f;
            BendTransmission = 1f;
            CargoLoad = 0f;
            rememberedLimit = 0f;
            Split = pinned = false;
        }

        internal void RememberWithinLimit(Vector2 waist, float limit)
        {
            waistWithinLimit = waist;
            rememberedLimit = limit;
        }

        internal bool TryLastWithinLimit(float limit, out Vector2 waist)
        {
            waist = waistWithinLimit;
            return Mathf.Abs(rememberedLimit - limit) < 0.003f;
        }

        internal bool Resolve(Vector2 start, Vector2 end)
        {
            points.Clear();
            Length = 0f;
            BendTransmission = 1f;
            start = ExposeAnchor(start, previousRoute.Count > 0 ? previousRoute[0].Point : start);
            end = ExposeAnchor(end, previousRoute.Count > 0 ? previousRoute[previousRoute.Count - 1].Point : end);
            if (pinned && ClearSpan(start, end))
            {
                wraps.Clear();
                FinishRoute(start, end);
                return true;
            }
            if (Time.unscaledTime >= retryAt)
            {
                if (FindWraps(start, end) || RestorePreviousRoute(start, end))
                {
                    FinishRoute(start, end);
                    return true;
                }
                if (ClearSpan(start, end))
                {
                    wraps.Clear();
                    FinishRoute(start, end);
                    return true;
                }
                retryAt = Time.unscaledTime + BlockedRetry;
            }
            KeepTensionAtWall(start, end);
            return false;
        }

        private bool FindWraps(Vector2 start, Vector2 end)
        {
            for (int i = wraps.Count - 1; i >= 0; --i)
                if (!Usable(wraps[i])) wraps.RemoveAt(i);

            // Keep a wrap while its neighbours cannot see each other across the solid.
            for (int i = 0; i < wraps.Count;)
            {
                Vector2 before = i == 0 ? start : wraps[i - 1].Point;
                Vector2 after = i + 1 == wraps.Count ? end : wraps[i + 1].Point;
                if (ClearSpan(before, after)) wraps.RemoveAt(i);
                else ++i;
            }

            for (int i = 0; i <= wraps.Count; ++i)
            {
                Vector2 a = i == 0 ? start : wraps[i - 1].Point;
                Vector2 b = i == wraps.Count ? end : wraps[i].Point;
                var obstacle = FirstBlock(a, b);
                if (obstacle == null) continue;
                if (!FindDetour(a, b, obstacle) || wraps.Count + detour.Count > MaxNodes - 2) return false;
                wraps.InsertRange(i, detour);
                i += detour.Count;
            }
            return true;
        }

        private bool Usable(Corner corner) =>
            (ReferenceEquals(corner.Surface, null) || IsSolid(corner.Surface)) && ClearPoint(corner.Point);

        private bool RestorePreviousRoute(Vector2 start, Vector2 end)
        {
            if (previousRoute.Count < 2 || previousRoute.Count > MaxNodes - 2) return false;
            Vector2 last = start;
            foreach (Corner turn in previousRoute)
            {
                if (!Usable(turn) || !ClearSpan(last, turn.Point)) return false;
                last = turn.Point;
            }
            if (!ClearSpan(last, end)) return false;
            wraps.Clear();
            wraps.AddRange(previousRoute);
            return true;
        }

        private void FinishRoute(Vector2 start, Vector2 end)
        {
            Split = pinned = false;
            retryAt = 0f;
            previousRoute.Clear();
            previousRoute.Add(new Corner(start));
            previousRoute.AddRange(wraps);
            previousRoute.Add(new Corner(end));
            points.Add(start);
            foreach (Corner wrap in wraps) points.Add(wrap.Point);
            points.Add(end);
            for (int i = 1; i < points.Count; ++i) Length += Vector2.Distance(points[i - 1], points[i]);
            // Each supported change of direction adds a little resistance, not each rendered segment.
            // Do not infer a turn across the missing middle of a split path.
            for (int i = 0; i < wraps.Count; ++i)
            {
                if (wraps[i].Surface == null) continue;
                Vector2 incoming = points[i + 1] - points[i];
                Vector2 outgoing = points[i + 2] - points[i + 1];
                if (incoming.sqrMagnitude < 0.0001f || outgoing.sqrMagnitude < 0.0001f) continue;
                float turn = Mathf.Clamp01(1f - Vector2.Dot(incoming.normalized, outgoing.normalized));
                BendTransmission *= 1f - BendLossAtRightAngle * turn;
            }
            BendTransmission = Mathf.Max(MinimumBendTransmission, BendTransmission);
            previousLength = Length;
        }

        private Vector2 ExposeAnchor(Vector2 anchor, Vector2 previous)
        {
            if (ClearPoint(anchor)) return anchor;
            // The character's waist and some item pivots can sit a few pixels inside the terrain.
            for (int ring = 1; ring <= 4; ++ring)
            {
                float best = float.PositiveInfinity;
                Vector2 exposed = anchor;
                for (int heading = 0; heading < 8; ++heading)
                {
                    float angle = heading * Mathf.PI * 0.25f;
                    Vector2 candidate = anchor + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (0.16f * ring);
                    float change = (candidate - previous).sqrMagnitude;
                    if (change >= best || !ClearPoint(candidate)) continue;
                    best = change;
                    exposed = candidate;
                }
                if (best < float.PositiveInfinity) return exposed;
            }
            return anchor;
        }

        private void KeepTensionAtWall(Vector2 start, Vector2 end)
        {
            if (!pinned || !Usable(nearPin) || !Usable(farPin))
            {
                nearPin = ContactFrom(start, end);
                farPin = ContactFrom(end, start);
                blockedLength = Mathf.Max(Vector2.Distance(nearPin.Point, farPin.Point),
                    previousLength - Vector2.Distance(start, nearPin.Point) - Vector2.Distance(end, farPin.Point));
                pinned = true;
            }
            if (!ClearSpan(start, nearPin.Point)) nearPin = ContactFrom(start, nearPin.Point);
            if (!ClearSpan(end, farPin.Point)) farPin = ContactFrom(end, farPin.Point);
            blockedLength = Mathf.Max(blockedLength, Vector2.Distance(nearPin.Point, farPin.Point));
            points.Add(start);
            points.Add(nearPin.Point);
            points.Add(farPin.Point);
            points.Add(end);
            Length = Vector2.Distance(start, nearPin.Point) + blockedLength + Vector2.Distance(farPin.Point, end);
            Split = true;
        }

        private Corner ContactFrom(Vector2 a, Vector2 b)
        {
            if (!TryBlock(a, b, out var hit)) return new Corner(b);
            Vector2 contact = a + (b - a).normalized * Mathf.Max(0f, hit.distance - Skin * 2f);
            return new Corner(contact, hit.collider);
        }

        internal bool ClearSpan(Vector2 a, Vector2 b) => FirstBlock(a, b) == null;

        private Collider2D FirstBlock(Vector2 a, Vector2 b)
            => TryBlock(a, b, out var hit) ? hit.collider : null;

        private bool TryBlock(Vector2 a, Vector2 b, out RaycastHit2D nearest)
        {
            nearest = default;
            Vector2 delta = b - a;
            float distance = delta.magnitude;
            if (distance < 0.0001f) return false;
            Vector2 direction = delta / distance;
            Physics2D.CircleCast(a, Radius, direction, Solids, hits, distance);
            float best = float.PositiveInfinity;
            foreach (var hit in hits)
            {
                if (hit.distance >= best || !IsSolid(hit.collider)) continue;
                if (hit.distance < Skin && MovingAway(hit.collider, a, direction)) continue;
                best = hit.distance;
                nearest = hit;
            }
            return best < float.PositiveInfinity;
        }

        private static bool MovingAway(Collider2D collider, Vector2 point, Vector2 direction)
        {
            Vector2 outward = point - collider.ClosestPoint(point);
            return outward.sqrMagnitude > 0.000001f && Vector2.Dot(outward.normalized, direction) >= -0.01f;
        }

        private bool ClearPoint(Vector2 point)
        {
            Physics2D.OverlapCircle(point, Radius + Skin, Solids, overlaps);
            foreach (var collider in overlaps)
                if (IsSolid(collider)) return false;
            return true;
        }

        internal float ClearMotion(Rigidbody2D body, Vector2 direction, float distance)
        {
            body.Cast(direction, Solids, hits, distance + Skin);
            foreach (var hit in hits)
            {
                if (!IsSolid(hit.collider)) continue;
                if (hit.distance < Skin && MovingAway(hit.collider, body.position, direction)) continue;
                distance = Mathf.Min(distance, Mathf.Max(0f, hit.distance - Skin));
            }
            return distance;
        }

        internal bool TryLowStep(Rigidbody2D item, float side, float wearerHeight, out bool overTop)
        {
            overTop = false;
            const float reach = 0.10f;
            const float cell = 1f;
            Vector2 forward = Vector2.right * side;
            item.GetAttachedColliders(cargoColliders);
            Bounds bounds = default;
            bool hasBounds = false;
            foreach (var shape in cargoColliders)
            {
                if (!shape.isActiveAndEnabled || shape.isTrigger) continue;
                if (hasBounds) bounds.Encapsulate(shape.bounds);
                else bounds = shape.bounds;
                hasBounds = true;
            }
            if (!hasBounds) return false;

            // Sample the wall at the item's lower edge, then its top at the same x.
            // Tilemap collider bounds can cover a whole chunk; they do not tell us the step height.
            Vector2 toe = new Vector2(bounds.center.x + side * Mathf.Max(0f, bounds.extents.x - 2f * Skin),
                bounds.min.y - 6f * Skin);
            if (!FindStepFace(toe, forward, reach + 2f * Skin, out var face))
            {
                // At ground level the lower sample can be in the floor.
                toe.y = bounds.min.y + 2f * Skin;
                if (!FindStepFace(toe, forward, reach + 2f * Skin, out face)) return false;
            }
            Vector2 inside = face.point + forward * (3f * Skin);
            if (!FindStepFace(inside + Vector2.up * (cell + 4f * Skin), Vector2.down,
                cell + 4f * Skin, out var top)) return false;
            float rise = top.point.y - bounds.min.y;
            if (rise > cell + Skin || wearerHeight < top.point.y + 0.08f) return false;

            // Check both legs of the route with the whole cargo footprint, not just its rope pivot.
            // A slight inset allows a sweep tangent to the wall the item is already touching.
            Vector2 center = bounds.center;
            Vector2 footprint = new Vector2(Mathf.Max(Skin, bounds.size.x - 2f * Skin), bounds.size.y);
            float lift = Mathf.Max(0f, rise + 3f * Skin);
            if ((lift > 0f && !ClearCargoSweep(center, footprint, Vector2.up, lift)) ||
                !ClearCargoSweep(center + Vector2.up * lift, footprint, forward, bounds.size.x + reach)) return false;
            overTop = rise <= -Skin;
            return true;
        }

        private bool FindStepFace(Vector2 origin, Vector2 direction, float distance, out RaycastHit2D face)
        {
            face = default;
            Physics2D.Raycast(origin, direction, Solids, hits, distance);
            foreach (var hit in hits)
            {
                if (!IsSolid(hit.collider)) continue;
                // A zero-distance result can be the inside of a taller wall, not a walkable top.
                if (hit.distance <= 0f || Vector2.Dot(hit.normal, direction) > -0.7f) return false;
                face = hit;
                return true;
            }
            return false;
        }

        private bool ClearCargoSweep(Vector2 center, Vector2 size, Vector2 direction, float distance)
        {
            Physics2D.BoxCast(center, size, 0f, direction, Solids, hits, distance);
            foreach (var hit in hits)
            {
                if (!IsSolid(hit.collider)) continue;
                if (hit.distance <= Skin && MovingAway(hit.collider, center, direction)) continue;
                return false;
            }
            return true;
        }

        internal bool IsSqueezed(Rigidbody2D item, Vector2 direction)
        {
            // A U-shaped clearance test based on purely lateral casts misreads an open floor-wall
            // corner as two jaws. Test both sides while advancing toward the next rope segment.
            Vector2 side = new Vector2(-direction.y, direction.x);
            Vector2 forward = direction * 2f;
            const float probe = 0.12f;
            const float tight = 0.078f; // 0.035 world units of sideways clearance at this angle
            return ClearMotion(item, (forward + side).normalized, probe) <= tight &&
                ClearMotion(item, (forward - side).normalized, probe) <= tight;
        }

        internal Vector2 ProjectAtWall(Rigidbody2D body, Vector2 pull)
        {
            if (pull.sqrMagnitude < 0.0001f) return Vector2.zero;
            body.GetContacts(Solids, contacts);
            foreach (var point in contacts)
            {
                var other = point.collider.attachedRigidbody == body ? point.otherCollider : point.collider;
                if (!IsSolid(other)) continue;
                Vector2 normal = point.normal;
                if (Vector2.Dot(normal, body.worldCenterOfMass - point.point) < 0f) normal = -normal;
                pull -= normal * Mathf.Min(0f, Vector2.Dot(pull, normal));
            }

            if (pull.sqrMagnitude < 0.0001f) return Vector2.zero;
            body.Cast(pull.normalized, Solids, hits, 0.035f);
            foreach (var hit in hits)
            {
                if (!IsSolid(hit.collider) || hit.distance > 0.03f) continue;
                Vector2 normal = hit.normal;
                if (hit.distance <= Skin)
                {
                    Vector2 outside = body.worldCenterOfMass - hit.collider.ClosestPoint(body.worldCenterOfMass);
                    if (outside.sqrMagnitude > 0.000001f) normal = outside.normalized;
                }
                pull -= normal * Mathf.Min(0f, Vector2.Dot(pull, normal));
            }
            return pull;
        }

        private bool FindDetour(Vector2 a, Vector2 b, Collider2D first)
        {
            nodes.Clear();
            obstacles.Clear();
            detour.Clear();
            nodes.Add(new Corner(a));
            nodes.Add(new Corner(b));
            obstacles.Add(first);
            for (int i = 0; i < obstacles.Count && nodes.Count < MaxNodes; ++i)
            {
                AddCorners(obstacles[i], a, b);
                if (Search()) return true;
            }
            return false;
        }

        private bool Search()
        {
            int count = nodes.Count;
            for (int i = 0; i < count; ++i)
            {
                costs[i] = float.PositiveInfinity;
                from[i] = -1;
                visited[i] = false;
            }
            costs[0] = 0f;
            while (true)
            {
                int current = -1;
                float best = float.PositiveInfinity;
                for (int i = 0; i < count; ++i)
                {
                    float estimate = costs[i] + Vector2.Distance(nodes[i].Point, nodes[1].Point);
                    if (!visited[i] && estimate < best)
                    {
                        current = i;
                        best = estimate;
                    }
                }
                if (current < 0) return false;
                if (current == 1)
                {
                    for (int i = from[1]; i > 0; i = from[i]) detour.Add(nodes[i]);
                    detour.Reverse();
                    return detour.Count > 0;
                }
                visited[current] = true;
                Vector2 point = nodes[current].Point;
                for (int i = 1; i < count; ++i)
                {
                    if (visited[i]) continue;
                    Vector2 candidate = nodes[i].Point;
                    float cost = costs[current] + Vector2.Distance(point, candidate);
                    if (cost >= costs[i]) continue;
                    var blocker = FirstBlock(point, candidate);
                    if (blocker != null)
                    {
                        if (obstacles.Count < MaxObstacles && !obstacles.Contains(blocker)) obstacles.Add(blocker);
                        continue;
                    }
                    costs[i] = cost;
                    from[i] = current;
                }
            }
        }

        private void AddCorners(Collider2D collider, Vector2 a, Vector2 b)
        {
            // A terrain chunk's bounds include empty caves. Read its actual Box2D hulls instead.
            shapeGroup.Clear();
            int count = collider.GetShapes(shapeGroup);
            var transform = shapeGroup.localToWorldMatrix;
            uniqueVertices.Clear();
            vertices.Clear();
            for (int i = 0; i < count; ++i)
            {
                var shape = shapeGroup.GetShape(i);
                for (int j = 0; j < shape.vertexCount; ++j)
                {
                    Vector2 point = transform.MultiplyPoint3x4(shapeGroup.GetShapeVertex(i, j));
                    if (uniqueVertices.Add(point)) vertices.Add((point, CornerOffset + shape.radius));
                }
            }

            vertices.Sort((left, right) => (Vector2.Distance(left.point, a) + Vector2.Distance(left.point, b))
                .CompareTo(Vector2.Distance(right.point, a) + Vector2.Distance(right.point, b)));
            int limit = Mathf.Min(MaxNodes, nodes.Count + CornersPerCollider);
            foreach (var vertex in vertices)
            {
                for (int heading = 0; heading < 8 && nodes.Count < limit; ++heading)
                {
                    float angle = (heading + 1) * Mathf.PI * 0.25f;
                    AddCandidate(collider, vertex.point + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * vertex.offset);
                }
                if (nodes.Count >= limit) break;
            }
        }

        private void AddCandidate(Collider2D collider, Vector2 point)
        {
            if (nodes.Count >= MaxNodes || !ClearPoint(point)) return;
            foreach (Corner node in nodes)
                if ((point - node.Point).sqrMagnitude < 0.0144f) return;
            nodes.Add(new Corner(point, collider));
        }
    }
}
