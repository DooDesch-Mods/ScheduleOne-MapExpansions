using UnityEngine;

namespace MapExpansions
{
    /// <summary>
    /// A main-world object copied into the expansion, such as a shop's interior or its doors. The copy keeps the
    /// template's place relative to <see cref="Frame"/>, and the frame stands at <see cref="At"/>: when the expansion
    /// holds the same building as the main world, the frame is the main building and <see cref="At"/> the expansion's,
    /// so an interior lands in the expansion's walls as it stood in the main world's. Networked parts below the
    /// template (doors) are spawned by the host, so they open and close for everyone.
    /// </summary>
    public sealed class CopyDefinition
    {
        /// <summary>Stable id inside the expansion; networked parts of the copy are registered under it.</summary>
        public string Id { get; set; }

        /// <summary>
        /// Path of the template in the main world, from a scene root or from any object: "Pawn shop/Interior" is the
        /// child "Interior" of the first object called "Pawn shop". Objects of expansions never match.
        /// </summary>
        public string Template { get; set; }

        /// <summary>A vanilla Resources GameObject path, used with VisualOnly for static decoration.</summary>
        public string Resource { get; set; }
        /// <summary>Optional visual child path below the loaded Resources prefab.</summary>
        public string ResourceRoot { get; set; }
        /// <summary>Strips scripts, network components, audio and physics bodies from the inactive copy using the source whitelist.</summary>
        public bool VisualOnly { get; set; }

        /// <summary>Overrides the native lights after stripping visual-only copies; null keeps their source state.</summary>
        public bool? LightsOn { get; set; }

        /// <summary>Overrides the reach of the copy's native lights in metres; null keeps their source range. A lamp copied close to an outer wall needs less than the room it came from.</summary>
        public float? LightRange { get; set; }

        /// <summary>Overrides the brightness of the copy's native lights; null keeps their source value. A shorter reach also dims what the lamp still reaches.</summary>
        public float? LightIntensity { get; set; }

        /// <summary>
        /// Path of a main-world ModularSwitch, or of a main-world lamp with a ToggleableLight (a walkway light its timer
        /// turns on). The copy's lamps and their glowing surfaces then follow that switch or lamp on every peer, starting
        /// from its current state; a visual-only copy has no lamp script the switch could reach.
        /// "copy:&lt;id&gt;" names a networked copy of a ModularSwitch in the same world state instead (VisualOnly=false),
        /// so a new room gets a wall switch of its own; the lamps follow it once the host has spawned it.
        /// </summary>
        public string LightSwitch { get; set; }

        /// <summary>The main-world object whose place <see cref="At"/> gives. Empty means the template itself.</summary>
        public string Frame { get; set; }

        /// <summary>Where the frame stands, in expansion-local coordinates. Not used when <see cref="Onto"/> is set.</summary>
        public LocalPoint At { get; set; }

        /// <summary>
        /// Euler angles in degrees that tilt the frame at <see cref="At"/> in its own axes after its yaw, such as a
        /// handrail laid along a stair of another pitch. Zero keeps the frame upright. Not used when <see cref="Onto"/>
        /// is set; <see cref="OntoRotation"/> turns that frame.
        /// </summary>
        public Vector3 Tilt { get; set; }

        /// <summary>
        /// Path of an object of the expansion's source the frame stands on instead of <see cref="At"/>, such as the
        /// expansion's own static door a working door replaces: "Pawn shop/Metal Glass Door (Static)". The frame takes
        /// its place and its full rotation, tilt included, moved by <see cref="OntoOffset"/> and turned by
        /// <see cref="OntoRotation"/> in that object's own axes.
        /// </summary>
        public string Onto { get; set; }

        /// <summary>Offset of the frame from <see cref="Onto"/>, in that object's axes.</summary>
        public Vector3 OntoOffset { get; set; }

        /// <summary>Euler angles that turn the frame against <see cref="Onto"/>, in that object's axes.</summary>
        public Vector3 OntoRotation { get; set; }

        /// <summary>Scale of the copy against the main world, for an expansion building built smaller.</summary>
        public float Scale { get; set; } = 1f;

        /// <summary>
        /// The template's own renderer and collider come along. False takes only what lies below it, for a shell whose
        /// contents are fitted into the expansion's own shell.
        /// </summary>
        public bool OwnMesh { get; set; } = true;

        /// <summary>Extracts each batched renderer's selected submeshes, so repeated copies draw independently.</summary>
        public bool IndependentMesh { get; set; }

        /// <summary>Paths below the template that are left out of the copy, such as a door to a room the expansion lacks.</summary>
        public List<string> Exclude { get; private set; } = new();

        /// <summary>
        /// Areas taken out of the copy's look, in the main world's coordinates like the template: every drawn triangle
        /// that reaches into one is dropped and its part outside is drawn again. Colliders are not cut. A part drawn
        /// from a static batch is cut only when the copy has <see cref="IndependentMesh"/>.
        /// </summary>
        public List<Bounds> Cuts { get; private set; } = new();

        /// <summary>
        /// Boxes added to the copy, in the main world's coordinates like the template: panels with a loaded material for
        /// a side the original leaves open, and invisible blocks for a collider that would reach through the
        /// expansion's walls.
        /// </summary>
        public List<BoxDefinition> Boxes { get; private set; } = new();

        /// <summary>The panels among <see cref="Boxes"/>.</summary>
        public IEnumerable<BoxDefinition> Panels => Boxes.Where(b => b.Kind == BoxKind.Panel);

        /// <summary>The blocks among <see cref="Boxes"/>.</summary>
        public IEnumerable<BoxDefinition> Blocks => Boxes.Where(b => b.Kind == BoxKind.Block);

        /// <summary>Which world <see cref="Template"/> and <see cref="Frame"/> are found in.</summary>
        public WorldSide TemplateSide { get; set; } = WorldSide.Main;

        /// <summary>
        /// A glTF binary file to place instead of a template: "kiosk.glb" is <c>Mods/&lt;expansion&gt;/models/kiosk.glb</c>
        /// or an embedded resource of the layer's assembly whose name ends in ".kiosk.glb". Every peer builds it itself.
        /// </summary>
        public string Model { get; set; }

        /// <summary>Which collider a <see cref="Model"/> gets.</summary>
        public ModelCollider Collider { get; set; } = ModelCollider.Mesh;

        /// <summary>
        /// Item id of a buildable game item to place instead of a template, such as "floorlamp". The host spawns it for
        /// everyone; it stays out of the save and cannot be picked up.
        /// </summary>
        public string Prefab { get; set; }

        /// <summary>
        /// Whether NPCs walk around the copy: a NavMesh obstacle carves its outline out of the walkable ground. Null
        /// takes the default: on for models, game prefabs and copies a layer adds, off for the copies of the code
        /// definition.
        /// </summary>
        public bool? Obstacle { get; set; }

        /// <summary>Set for a copy a layer or the map editor adds; decides the default of <see cref="Obstacle"/>.</summary>
        internal bool Added { get; set; }

        /// <summary>What the copy is made from, for log lines: a model, a game prefab or a template.</summary>
        internal string Source => !string.IsNullOrEmpty(Resource) ? $"resource '{Resource}'" : !string.IsNullOrEmpty(Model) ? $"model '{Model}'" : !string.IsNullOrEmpty(Prefab) ? $"prefab '{Prefab}'" : $"'{Template}'";

        public CopyDefinition() { }

        /// <summary>A copy of this definition with its own lists and boxes, for a layer to change.</summary>
        internal CopyDefinition Clone()
        {
            var c = (CopyDefinition)MemberwiseClone();
            c.Exclude = new List<string>(Exclude);
            c.Cuts = new List<Bounds>(Cuts);
            c.Boxes = Boxes.Select(b => b.Clone()).ToList();
            return c;
        }

        public CopyDefinition(string id, string template, string frame, LocalPoint at)
        {
            Id = id;
            Template = template;
            Frame = frame;
            At = at;
        }

        /// <summary>A glTF model placed at a point of the expansion.</summary>
        public static CopyDefinition OfModel(string id, string file, LocalPoint at, ModelCollider collider = ModelCollider.Mesh) =>
            new() { Id = id, Model = file, At = at, Collider = collider };

        /// <summary>A buildable game item placed at a point of the expansion, spawned by the host.</summary>
        public static CopyDefinition OfPrefab(string id, string itemId, LocalPoint at) => new() { Id = id, Prefab = itemId, At = at };

        /// <summary>A copy whose frame stands on an object of the expansion's source.</summary>
        public static CopyDefinition OnObject(string id, string template, string frame, string onto,
            Vector3 offset = default, Vector3 rotation = default) =>
            new() { Id = id, Template = template, Frame = frame, Onto = onto, OntoOffset = offset, OntoRotation = rotation };

        /// <summary>Adds a panel to <see cref="Boxes"/>. Without an id it is "panel-1", "panel-2" in order.</summary>
        public CopyDefinition Panel(Vector3 min, Vector3 max, string material, string id = null) =>
            AddBox(BoxKind.Panel, min, max, material, id);

        /// <summary>Adds a block to <see cref="Boxes"/>. Without an id it is "block-1", "block-2" in order.</summary>
        public CopyDefinition Block(Vector3 min, Vector3 max, string id = null) => AddBox(BoxKind.Block, min, max, null, id);

        private CopyDefinition AddBox(BoxKind kind, Vector3 min, Vector3 max, string material, string id)
        {
            var b = new Bounds();
            b.SetMinMax(Vector3.Min(min, max), Vector3.Max(min, max));
            Boxes.Add(new BoxDefinition
            {
                Id = string.IsNullOrEmpty(id) ? Lifecycle.LayerMerge.BoxId(kind.ToString(), Boxes.Count(x => x.Kind == kind)) : id,
                Kind = kind,
                Box = b,
                Material = material,
            });
            return this;
        }
    }

    /// <summary>The collider of a glTF model.</summary>
    public enum ModelCollider
    {
        /// <summary>Nothing to walk into or stand on.</summary>
        None,
        /// <summary>One box around the whole model.</summary>
        Box,
        /// <summary>One mesh collider per part, exact but costlier.</summary>
        Mesh,
    }

    public enum BoxKind
    {
        /// <summary>A solid box drawn with a loaded material; the copy's own colliders stand around it.</summary>
        Panel,

        /// <summary>An invisible box collider that blocks the player.</summary>
        Block,
    }

    /// <summary>A box of a copy, in the main world's coordinates like the copy's template.</summary>
    public sealed class BoxDefinition
    {
        /// <summary>Stable id inside its copy, which a map layer uses to replace or remove the box.</summary>
        public string Id { get; set; }

        public BoxKind Kind { get; set; }

        public Bounds Box { get; set; }

        /// <summary>For <see cref="BoxKind.Panel"/>: the name of a loaded material.</summary>
        public string Material { get; set; }

        /// <summary>
        /// For <see cref="BoxKind.Panel"/>: metres one repeat of the material's texture covers, measured in main-world
        /// coordinates so that neighbouring panels run on without a seam. 0 stretches the texture once over each face.
        /// </summary>
        public float TileMetres { get; set; }

        internal BoxDefinition Clone() => (BoxDefinition)MemberwiseClone();
    }

    /// <summary>What a shop's counter opens.</summary>
    public enum ShopKind
    {
        /// <summary>The main world's shop screen with <see cref="ShopDefinition.ShopCode"/>: its goods, prices and stock.</summary>
        Store,

        /// <summary>The pawn shop screen, where the player sells items.</summary>
        PawnShop,

        /// <summary>The barbershop screen, where the player changes hair and beard.</summary>
        Barbershop,
    }

    /// <summary>
    /// A shop with a seller at its counter, as in the main world: while the seller stands at the counter the player can
    /// talk to them and buy, and the shop's doors let the player in; otherwise the doors only let the player out.
    /// The seller's day, including when they walk to the counter, is the expansion's own schedule.
    /// </summary>
    public sealed class ShopDefinition
    {
        public string Id { get; set; }

        public ShopKind Kind { get; set; }

        /// <summary>For <see cref="ShopKind.Store"/>: the code of the main-world shop whose goods are sold, such as "gas_mart_west".</summary>
        public string ShopCode { get; set; }

        /// <summary>The NPC id of the seller.</summary>
        public string Seller { get; set; }

        /// <summary>Where the seller stands behind the counter, facing the customers.</summary>
        public LocalPoint Counter { get; set; }

        /// <summary>The seller counts as at the counter within this many metres of it.</summary>
        public float CounterReach { get; set; } = 1.5f;

        /// <summary>What the player says to buy. Empty uses the main world's line for the kind.</summary>
        public string ChoiceText { get; set; }

        /// <summary>The shop's interior, doors and props. Doors among them follow the seller.</summary>
        public List<CopyDefinition> Copies { get; } = new();

        /// <summary>
        /// For <see cref="ShopKind.Barbershop"/>: the main-world barbershop whose screen opens, and the object of the
        /// expansion's source that stands for it. The screen shows the player in the main barbershop's chair through
        /// its camera; while it is open, chair and camera stand in the expansion's shop as they stood in the main one.
        /// </summary>
        public string MainFrame { get; set; }

        /// <summary>See <see cref="MainFrame"/>.</summary>
        public string Onto { get; set; }
    }
}
