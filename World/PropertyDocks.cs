using Il2CppFishNet.Object;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.Delivery;
using Il2CppScheduleOne.Map;
using MapExpansions.Lifecycle;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Property = Il2CppScheduleOne.Property.Property;
using Object = UnityEngine.Object;

namespace MapExpansions.World
{
    internal sealed class PropertyDockLease
    {
        internal Property Property;
        internal LoadingDock Dock;
        internal ParkingLot Parking;
        internal GameObject Root;
        internal int Index;
        internal bool Attached;

        internal void CheckRemovable()
        {
            if (Dock != null && Dock.IsInUse) throw new InvalidOperationException($"property '{Property.PropertyCode}' dock {Index} is occupied");
            if (Parking?.ParkingSpots != null)
                foreach (var spot in Parking.ParkingSpots)
                    if (spot != null && spot.OccupantVehicle != null)
                        throw new InvalidOperationException($"property '{Property.PropertyCode}' dock {Index} has a parked vehicle");
            var deliveries = DeliveryManager.Instance;
            if (deliveries?.Deliveries != null)
                foreach (var delivery in deliveries.Deliveries)
                    if (delivery != null && delivery.DestinationCode == Property.PropertyCode && delivery.LoadingDockIndex == Index && delivery.Status != EDeliveryStatus.Completed)
                        throw new InvalidOperationException($"property '{Property.PropertyCode}' dock {Index} is referenced by delivery '{delivery.DeliveryID}'");
            if (deliveries?.DisplayedDeliveryHistory != null)
                foreach (var receipt in deliveries.DisplayedDeliveryHistory)
                    if (receipt != null && receipt.DestinationCode == Property.PropertyCode && receipt.LoadingDockIndex == Index)
                        throw new InvalidOperationException($"property '{Property.PropertyCode}' dock {Index} is referenced by retained delivery history");
        }

        internal void Remove()
        {
            if (Attached) CheckRemovable();
            if (Attached)
            {
                DockIndexPolicy.RequireTailRemoval(Property.LoadingDocks?.Length ?? 0, new[] { Index });
                if (Property.LoadingDocks[Index]?.Pointer != Dock.Pointer) throw new InvalidOperationException("added loading dock slot was replaced externally");
                Property.LoadingDocks = new Il2CppReferenceArray<LoadingDock>(Property.LoadingDocks.Take(Index).ToArray());
                Attached = false;
            }
            if (Root != null) Root.SetActive(false);
            ReleaseGuids();
            if (Root != null) Object.Destroy(Root);
        }

        internal void ReleaseGuids()
        {
            GuidLeases.Release(Dock, $"dock {Index}");
            GuidLeases.Release(Parking, $"dock {Index} parking");
        }
    }

    internal static class PropertyDocks
    {
        internal static IEnumerable<string> Validate(PropertyDockDefinition def)
        {
            if (def == null) { yield return "dock definition is null"; yield break; }
            if (string.IsNullOrWhiteSpace(def.Id) || string.IsNullOrWhiteSpace(def.TemplatePropertyCode)) yield return "dock needs an id and template property code";
            if (def.Index < 0 || def.TemplateDockIndex < 0) yield return "dock indices must be nonnegative";
            foreach (var point in new LocalPoint?[] { def.At, def.Entry, def.Exit, def.HiddenVehicleAccess }.Concat((def.ExtraWorkerAccess ?? new List<LocalPoint>()).Select(p => (LocalPoint?)p)))
                if (point.HasValue && (!float.IsFinite(point.Value.Position.x) || !float.IsFinite(point.Value.Position.y) ||
                    !float.IsFinite(point.Value.Position.z) || !float.IsFinite(point.Value.Yaw))) yield return "dock placement contains a non-finite coordinate";
        }

        /// <summary>
        /// Whether the dock has a place. A definition may get it after registration, so this is required when the dock is
        /// applied and only warned about when it is registered.
        /// </summary>
        internal static bool HasPlacement(PropertyDockDefinition def) => def.At.Position != Vector3.zero || def.At.Yaw != 0f;

        internal static void CheckRemovalOrder(IEnumerable<PropertyDockLease> leases)
        {
            foreach (var group in leases.Where(x => x.Attached).GroupBy(x => x.Property.Pointer))
            {
                var property = group.First().Property;
                DockIndexPolicy.RequireTailRemoval(property.LoadingDocks?.Length ?? 0, group.Select(x => x.Index));
                foreach (var lease in group)
                    if (property.LoadingDocks[lease.Index]?.Pointer != lease.Dock?.Pointer)
                        throw new InvalidOperationException($"property '{property.PropertyCode}' added loading dock slot {lease.Index} was replaced externally");
            }
        }

        internal static PropertyDockLease Apply(string expansion, string extension, Property property, PropertyDockDefinition def)
        {
            var errors = Validate(def).ToArray();
            if (errors.Length > 0) throw new InvalidOperationException(string.Join("; ", errors));
            if (!HasPlacement(def)) throw new InvalidOperationException($"dock '{def.Id}' has no At; a dock needs a world position");
            DockIndexPolicy.RequireAppend(property.LoadingDocks?.Length ?? 0, def.Index);
            Property sourceProperty = null;
            foreach (var candidate in Property.Properties)
                if (candidate != null && candidate.PropertyCode == def.TemplatePropertyCode) { sourceProperty = candidate; break; }
            if (sourceProperty?.LoadingDocks == null || def.TemplateDockIndex >= sourceProperty.LoadingDocks.Length)
                throw new InvalidOperationException($"dock '{def.Id}' template '{def.TemplatePropertyCode}' has no dock {def.TemplateDockIndex}");
            var source = sourceProperty.LoadingDocks[def.TemplateDockIndex];
            if (source == null) throw new InvalidOperationException($"dock '{def.Id}' template is null");
            var dockGuid = new Il2CppSystem.Guid(Places.StableGuid(expansion, "property-dock", extension + "/" + def.Id).ToString());
            var lotGuid = new Il2CppSystem.Guid(Places.StableGuid(expansion, "property-dock-lot", extension + "/" + def.Id).ToString());
            GuidLeases.RequireFree(dockGuid, $"dock '{def.Id}'");
            GuidLeases.RequireFree(lotGuid, $"dock '{def.Id}' parking");
            var root = new GameObject($"MapExpansions.{expansion}.{extension}.Dock.{def.Id}");
            root.SetActive(false);
            root.transform.SetParent(property.transform, true);
            var lease = new PropertyDockLease { Property = property, Root = root, Index = def.Index };
            try
            {
                var copy = Object.Instantiate(source.gameObject, root.transform);
                copy.name = def.Id;
                CulledShadows.Restore(source, copy, $"dock '{def.Id}'");
                copy.transform.SetPositionAndRotation(def.At.Position, Quaternion.Euler(0, def.At.Yaw, 0));
                copy.transform.localScale = source.transform.lossyScale;
                var dock = copy.GetComponent<LoadingDock>();
                lease.Dock = dock;
                if (dock == null || copy.GetComponentsInChildren<LoadingDock>(true).Length != 1 || copy.GetComponentsInChildren<NetworkObject>(true).Length != 0)
                    throw new InvalidOperationException($"dock '{def.Id}' template must contain one local dock and no network objects");
                RequireInside(copy.transform, dock.VehicleDetector?.transform, "vehicle detector");
                RequireInside(copy.transform, dock.Parking?.transform, "parking lot");
                RequireInside(copy.transform, dock.uiPoint, "UI point");
                if (dock.accessPoints == null || dock.accessPoints.Length == 0) throw new InvalidOperationException("loading dock has no worker access point");
                foreach (var point in dock.accessPoints) RequireInside(copy.transform, point, "worker access point");
                var parking = dock.Parking;
                lease.Parking = parking;
                if (copy.GetComponentsInChildren<ParkingLot>(true).Length != 1) throw new InvalidOperationException("loading dock must contain exactly one parking lot");
                RequireInside(copy.transform, parking.EntryPoint, "road entry");
                RequireInside(copy.transform, parking.HiddenVehicleAccessPoint, "hidden vehicle access");
                if (parking.UseExitPoint) RequireInside(copy.transform, parking.ExitPoint, "road exit");
                dock.BakedGUID = dockGuid.ToString(); dock._GUID_k__BackingField = dockGuid;
                parking.BakedGUID = lotGuid.ToString(); parking._GUID_k__BackingField = lotGuid;
                dock.ParentProperty = property;
                dock._DynamicOccupant_k__BackingField = null; dock._StaticOccupant_k__BackingField = null;
                dock.InputSlots = new Il2CppSystem.Collections.Generic.List<Il2CppScheduleOne.ItemFramework.ItemSlot>();
                dock.OutputSlots = new Il2CppSystem.Collections.Generic.List<Il2CppScheduleOne.ItemFramework.ItemSlot>();
                foreach (var detector in copy.GetComponentsInChildren<Il2CppScheduleOne.DevUtilities.VehicleDetector>(true))
                {
                    detector.vehicles = new Il2CppSystem.Collections.Generic.List<Il2CppScheduleOne.Vehicles.LandVehicle>();
                    detector.closestVehicle = null;
                    // The detector switches its triggers off while no vehicle is within 20 m and keeps that state in a
                    // field the copy does not inherit: the copy starts believing its triggers are on. A template far
                    // from any car hands over switched-off triggers, and with a car near the copy they would never come
                    // back on, so a vehicle standing in the bay would not block it.
                    int off = 0;
                    foreach (var trigger in detector.GetComponentsInChildren<Collider>(true))
                        if (!trigger.enabled) { trigger.enabled = true; off++; }
                    if (off > 0)
                        Core.Log.Msg($"property dock: '{expansion}/{extension}/{def.Id}' switched {off} vehicle trigger(s) of the template back on");
                }
                parking.ParkingSpots = new Il2CppSystem.Collections.Generic.List<ParkingSpot>();
                var spots = copy.GetComponentsInChildren<ParkingSpot>(true);
                if (spots.Length == 0) throw new InvalidOperationException("loading dock parking lot has no parking spot");
                foreach (var spot in spots)
                {
                    RequireInside(copy.transform, spot.AlignmentPoint, "parking alignment point");
                    spot._parentParentLot = parking;
                    spot._OccupantVehicle_k__BackingField = null;
                }
                OverridePoint(parking.EntryPoint, def.Entry);
                OverridePoint(parking.ExitPoint, def.Exit);
                OverridePoint(parking.HiddenVehicleAccessPoint, def.HiddenVehicleAccess);
                AddWorkerAccess(dock, copy.transform, def, $"{expansion}/{extension}/{def.Id}");
                FitMarkingsToGround(copy, $"{expansion}/{extension}/{def.Id}");
                var docks = property.LoadingDocks?.ToList() ?? new List<LoadingDock>();
                docks.Add(dock);
                property.LoadingDocks = new Il2CppReferenceArray<LoadingDock>(docks.ToArray());
                lease.Attached = true;
                // A joining client gets the host's world states before the game switches the property root on, and
                // LoadingDock, ParkingLot and ParkingSpot register themselves only in Awake. They look up nothing above
                // the copy, so the dock wakes at the scene root and then goes back under the property.
                bool asleep = !property.gameObject.activeInHierarchy;
                root.transform.SetParent(null, true);
                copy.SetActive(true);
                root.SetActive(true);
                root.transform.SetParent(property.transform, true);
                if (asleep)
                    Core.Log.Msg($"property dock: '{expansion}/{extension}/{def.Id}' woke at the scene root; property '{property.PropertyCode}' is inactive now and wakes the dock with it");
                if (Il2Cpp.GUIDManager.GetObject<LoadingDock>(dockGuid)?.Pointer != dock.Pointer ||
                    Il2Cpp.GUIDManager.GetObject<ParkingLot>(lotGuid)?.Pointer != parking.Pointer ||
                    property.LoadingDocks[def.Index]?.Pointer != dock.Pointer || dock.ParentProperty?.Pointer != property.Pointer || parking.ParkingSpots.Count != spots.Length)
                    throw new InvalidOperationException($"dock '{def.Id}' native registration readback failed");
                Core.Log.Msg($"property dock: '{expansion}/{extension}/{def.Id}' appended slot {def.Index} on '{property.PropertyCode}', GUID {dockGuid}");
                return lease;
            }
            catch (Exception original)
            {
                try { lease.Remove(); }
                catch (Exception cleanup) { throw new AggregateException("property dock build and cleanup failed", original, cleanup); }
                throw;
            }
        }

        /// <summary>Space kept between the ground and each face of a marking's projection box, in metres.</summary>
        private const float MarkingMargin = 0.05f;
        /// <summary>Spacing of the terrain samples under a marking, in metres.</summary>
        private const float MarkingSample = 0.25f;

        /// <summary>
        /// The painted "LOADING BAY" marking is a URP decal whose projection box is only a few centimetres deep, sized for
        /// the template's flat ground. Where a copy stands on sloped ground the terrain leaves the box and the paint is
        /// missing there, so each downward decal's box is deepened to hold the terrain under its footprint. Its angle
        /// fade keeps the paint off steep faces such as posts and tyres inside the deeper box.
        /// </summary>
        private static void FitMarkingsToGround(GameObject copy, string label)
        {
            var decals = copy.GetComponentsInChildren<DecalProjector>(true);
            if (decals.Length == 0) { Core.Log.Warning($"property dock: '{label}' has no decal marking; nothing fitted to the ground"); return; }
            var terrains = Terrain.activeTerrains;
            foreach (var decal in decals)
            {
                var t = decal.transform;
                if (Vector3.Dot(t.forward, Vector3.down) < 0.9f)
                {
                    Core.Log.Msg($"property dock: '{label}' decal '{t.name}' does not project down; left as it is");
                    continue;
                }
                var size = decal.size;
                var pivot = decal.pivot;
                // Forward points down, so the box's top face lies at the smaller forward depth.
                float top = (t.position + t.forward * (pivot.z - size.z * 0.5f)).y;
                float bottom = (t.position + t.forward * (pivot.z + size.z * 0.5f)).y;
                int nx = Mathf.Clamp(Mathf.CeilToInt(size.x / MarkingSample), 1, 64);
                int ny = Mathf.Clamp(Mathf.CeilToInt(size.y / MarkingSample), 1, 64);
                float high = float.MinValue, low = float.MaxValue;
                int missed = 0;
                for (int j = 0; j <= ny; j++)
                    for (int i = 0; i <= nx; i++)
                    {
                        var local = new Vector3(pivot.x + size.x * ((float)i / nx - 0.5f), pivot.y + size.y * ((float)j / ny - 0.5f), 0f);
                        var world = t.position + t.rotation * local;
                        float? ground = null;
                        foreach (var terrain in terrains)
                        {
                            if (terrain == null || terrain.terrainData == null) continue;
                            var p = terrain.transform.position;
                            var s = terrain.terrainData.size;
                            if (world.x < p.x || world.z < p.z || world.x > p.x + s.x || world.z > p.z + s.z) continue;
                            ground = terrain.SampleHeight(world) + p.y;
                            break;
                        }
                        if (!ground.HasValue) { missed++; continue; }
                        high = Mathf.Max(high, ground.Value);
                        low = Mathf.Min(low, ground.Value);
                    }
                if (high == float.MinValue)
                {
                    Core.Log.Warning($"property dock: '{label}' decal '{t.name}' stands over no terrain; left as it is");
                    continue;
                }
                if (missed > 0) Core.Log.Warning($"property dock: '{label}' decal '{t.name}' has {missed} samples over no terrain; fitted to the rest");
                float raise = Mathf.Max(0f, high + MarkingMargin - top);
                float lower = Mathf.Max(0f, bottom - (low - MarkingMargin));
                if (raise <= 0f && lower <= 0f)
                {
                    Core.Log.Msg($"property dock: '{label}' decal '{t.name}' already holds the ground ({low:F2}..{high:F2})");
                    continue;
                }
                decal.size = new Vector3(size.x, size.y, size.z + raise + lower);
                decal.pivot = new Vector3(pivot.x, pivot.y, pivot.z + (lower - raise) * 0.5f);
                Core.Log.Msg($"property dock: '{label}' decal '{t.name}' deepened from {size.z:F2} m to {decal.size.z:F2} m for ground {low:F2}..{high:F2}");
            }
        }

        private static void RequireInside(Transform root, Transform point, string role)
        {
            if (point == null || point.Pointer != root.Pointer && !point.IsChildOf(root))
                throw new InvalidOperationException($"loading dock {role} must be inside its copied hierarchy");
        }
        /// <summary>
        /// Appends the definition's extra worker access points to the dock. The template's points keep their slots, so the
        /// game's move of slot 0 behind a parked vehicle still works; the extra ones stay where they are put.
        /// </summary>
        private static void AddWorkerAccess(LoadingDock dock, Transform root, PropertyDockDefinition def, string label)
        {
            var extra = def.ExtraWorkerAccess;
            if (extra == null || extra.Count == 0) return;
            var points = dock.accessPoints.ToList();
            for (int i = 0; i < extra.Count; i++)
            {
                var point = new GameObject("MapExpansions.WorkerAccess." + i).transform;
                point.SetParent(root, false);
                point.SetPositionAndRotation(extra[i].Position, Quaternion.Euler(0, extra[i].Yaw, 0));
                points.Add(point);
            }
            dock.accessPoints = new Il2CppReferenceArray<Transform>(points.ToArray());
            Core.Log.Msg($"property dock: '{label}' has {points.Count} worker access point(s), {extra.Count} placed by the expansion at "
                + string.Join(" ", extra.Select(p => $"({p.Position.x:F2}, {p.Position.y:F2}, {p.Position.z:F2})")));
        }

        private static void OverridePoint(Transform target, LocalPoint? point)
        {
            if (!point.HasValue) return;
            if (target == null) throw new InvalidOperationException("loading dock override has no template point");
            target.SetPositionAndRotation(point.Value.Position, Quaternion.Euler(0, point.Value.Yaw, 0));
        }
    }
}
