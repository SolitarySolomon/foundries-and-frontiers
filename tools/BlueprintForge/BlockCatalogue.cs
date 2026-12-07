using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace BlueprintForge
{
    /// <summary>
    /// What a placed block actually is: the size of its shape in voxels, whether each side is
    /// solid and opaque, whether it can be stood on, whether it needs something under it,
    /// whether it falls, whether it has a block entity, and its textures and material.
    ///
    /// Every value is read from the install's blocktype and shape JSON, resolved the way the
    /// engine resolves them (BlockType defaults, RegistryObjectType.solveByType, CompositeShape,
    /// ShapeElement.GetLocalTransformMatrix). Which classes break when unsupported comes from
    /// catalogue/engine-classes.json, read out of the decompiled assemblies. Anything that
    /// cannot be read is listed in the entry's Unknown, never filled in.
    ///
    /// The one thing to remember: the engine's own SideSolid flags default to true on every
    /// side for a block whose JSON says nothing. Peat brick says nothing, so the engine calls
    /// a 5 x 2 x 7 voxel brick solid on all six sides. The shape box and the voxel fill are
    /// what tell a builder whether a block fills its cell; the flags alone do not.
    /// </summary>
    public class BlockCatalogue
    {
        public static readonly string[] Faces = { "north", "east", "south", "west", "up", "down" };

        public class Info
        {
            public string Code;
            public string BaseCode;
            public string File;
            public Dictionary<string, string> Variant;
            public string Class;
            public string EntityClass;
            public string Material;
            public string DrawType;
            public string RenderPass;
            public string Shape;
            public double[] ShapeRotation;
            /// <summary>The shape's bounding box in voxels (16 to a block), x1 y1 z1 x2 y2 z2. Can pass outside 0..16.</summary>
            public double[] Box;
            /// <summary>Fraction of the cell's 16^3 voxels the shape covers.</summary>
            public double Fill;
            /// <summary>Fraction of the top voxel layer (y 15 to 16) covered: whether a block above has something to sit on.</summary>
            public double TopFill;
            /// <summary>Fraction of the bottom voxel layer covered.</summary>
            public double BottomFill;
            public string Kind;
            public bool[] SideSolid = new bool[6];
            public bool[] SideOpaque = new bool[6];
            /// <summary>Collision boxes in block units. Empty means none: things walk through it.</summary>
            public List<double[]> Collision = new();
            public bool Standable;
            public double StandHeight;
            public bool FullSolidCube;
            /// <summary>Null when nothing holds it up but itself. Otherwise what it needs, and which engine code says so.</summary>
            public string NeedsSupport;
            /// <summary>The faces it must be attached through ("down", or a wall). Empty when it needs none or it is not known which.</summary>
            public List<string> SupportFaces = new();
            /// <summary>Sides that take an attachment whatever SideSolid says (behavior CanAttach, on fences).</summary>
            public List<string> AttachSides = new();
            public bool Falls;
            public bool HasBlockEntity;
            public List<string> Behaviors = new();
            public Dictionary<string, string> Textures = new(StringComparer.OrdinalIgnoreCase);
            public string TopTexture;
            public string SideTexture;
            public bool InCreativeInventory;
            public List<string> Unknown = new();
        }

        private readonly GameAssets game;
        private readonly Dictionary<string, Info> cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ShapeResult> shapeCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, JObject> engineClasses = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> behaviorNotes = new(StringComparer.OrdinalIgnoreCase);
        public readonly string EngineClassesFile;

        public BlockCatalogue(GameAssets game, string engineClassesFile)
        {
            this.game = game;
            EngineClassesFile = engineClassesFile;
            if (File.Exists(engineClassesFile) && GameAssets.TryParseObject(engineClassesFile) is JObject ec)
            {
                if (ec["classes"] is JObject cl) foreach (JProperty p in cl.Properties()) engineClasses[p.Name] = p.Value as JObject;
                if (ec["behaviors"] is JObject bh) foreach (JProperty p in bh.Properties()) behaviorNotes[p.Name] = (string)p.Value;
            }
        }

        public bool HasEngineClasses => engineClasses.Count > 0;

        /// <summary>The catalogue entry for a code, or null when it is not a block in this install.</summary>
        public Info Get(string code)
        {
            string path = GameAssets.StripDomain(code);
            if (cache.TryGetValue(path, out Info hit)) return hit;
            Info info = game.Resolve(path, out JObject type, out Dictionary<string, string> variant)
                ? Build(path, type, variant)
                : null;
            cache[path] = info;
            return info;
        }

        public IEnumerable<Info> All()
        {
            foreach (var (code, type, variant) in game.AllBlocks())
            {
                if (!cache.TryGetValue(code, out Info info)) cache[code] = info = Build(code, type, variant);
                yield return info;
            }
        }

        // --- one block --------------------------------------------------------------------

        private Info Build(string code, JObject type, Dictionary<string, string> variant)
        {
            var info = new Info
            {
                Code = code,
                BaseCode = (string)type.GetValue("code", StringComparison.OrdinalIgnoreCase),
                Variant = variant,
                File = RelAsset((string)type["__file"])
            };

            // The engine resolves every *ByType key, at every depth, against the full code,
            // and fills {group} placeholders in every string. Same here, on a copy.
            JObject j = (JObject)type.DeepClone();
            j.Remove("__file");
            SolveByType(j, code, variant);

            info.Class = Str(j, "class") ?? "Block";
            info.EntityClass = Str(j, "entityClass");
            info.HasBlockEntity = !string.IsNullOrEmpty(info.EntityClass);
            info.Material = Str(j, "blockmaterial") ?? "Stone";   // Block.BlockMaterial's default
            info.DrawType = Str(j, "drawtype") ?? "JSON";         // BlockType.DrawType's default
            // Newtonsoft reads enums case-insensitively; print the enum's own spelling.
            if (Enum.TryParse(info.DrawType, true, out Vintagestory.API.Client.EnumDrawType edt)) info.DrawType = edt.ToString();
            else info.Unknown.Add("draw type " + info.DrawType + " is not an EnumDrawType value");
            info.RenderPass = Str(j, "renderpass") ?? "Opaque";

            if (Get(j, "creativeinventory") is JObject ci)
            {
                foreach (JProperty tab in ci.Properties())
                {
                    if (tab.Value is JArray pats && pats.Any(p => GameAssets.WildcardMatch(GameAssets.StripDomain(Fill((string)p, variant)), code)))
                    {
                        info.InCreativeInventory = true;
                        break;
                    }
                }
            }

            ReadSides(j, info);
            ReadCollision(j, info);
            ReadBehaviors(j, info);
            ReadShape(j, info);
            ReadTextures(j, info);
            Classify(info);
            return info;
        }

        private static void ReadSides(JObject j, Info info)
        {
            // Block.SideSolid and SideOpaque are all true unless the JSON says otherwise.
            for (int i = 0; i < 6; i++) { info.SideSolid[i] = true; info.SideOpaque[i] = true; }
            var combined = FaceDict(Get(j, "sideSolidOpaqueAo"));
            var solid = FaceDict(Get(j, "sideSolid"));
            var opaque = FaceDict(Get(j, "sideOpaque"));
            if (combined != null)
            {
                // BlockType.ResolveDict: a side given in the combined dict fills any side
                // the specific dict does not name; a missing specific dict starts from all true.
                solid ??= new Dictionary<string, bool>();
                opaque ??= new Dictionary<string, bool>();
                foreach (var kv in combined)
                {
                    if (!solid.ContainsKey(kv.Key)) solid[kv.Key] = kv.Value;
                    if (!opaque.ContainsKey(kv.Key)) opaque[kv.Key] = kv.Value;
                }
            }
            for (int i = 0; i < 6; i++)
            {
                if (solid != null && solid.TryGetValue(Faces[i], out bool s)) info.SideSolid[i] = s;
                if (opaque != null && opaque.TryGetValue(Faces[i], out bool o)) info.SideOpaque[i] = o;
            }
        }

        /// <summary>BlockType.ResolveStringBoolDictFaces: horizontals, verticals, then all, each only filling faces not named.</summary>
        private static Dictionary<string, bool> FaceDict(JToken t)
        {
            if (t is not JObject o) return null;
            var d = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (JProperty p in o.Properties())
            {
                if (p.Value.Type == JTokenType.Boolean) d[p.Name.ToLowerInvariant()] = (bool)p.Value;
            }
            void Fill(string key, IEnumerable<string> faces)
            {
                if (!d.TryGetValue(key, out bool v)) return;
                foreach (string f in faces) if (!d.ContainsKey(f)) d[f] = v;
            }
            Fill("horizontals", new[] { "north", "east", "south", "west" });
            Fill("verticals", new[] { "up", "down" });
            Fill("all", Faces);
            return d;
        }

        private static void ReadCollision(JObject j, Info info)
        {
            // BlockType: CollisionBox defaults to the unit cube. An explicit null means none.
            // CollisionBoxes, CollisionSelectionBox and CollisionSelectionBoxes override it,
            // in that order (OnDeserialized).
            JToken box = Get(j, "collisionbox", out bool hasBox);
            JToken boxes = Get(j, "collisionboxes", out bool hasBoxes);
            JToken csBox = Get(j, "collisionSelectionBox", out bool hasCs);
            JToken csBoxes = Get(j, "collisionSelectionBoxes", out bool hasCss);

            List<double[]> result = new() { new double[] { 0, 0, 0, 1, 1, 1 } };
            if (hasBox) result = box == null || box.Type == JTokenType.Null ? new List<double[]>() : Cubes(box, info);
            if (hasBoxes && boxes != null && boxes.Type != JTokenType.Null) result = Cubes(boxes, info);
            if (hasCs && csBox != null && csBox.Type != JTokenType.Null) result = Cubes(csBox, info);
            if (hasCss && csBoxes != null && csBoxes.Type != JTokenType.Null) result = Cubes(csBoxes, info);
            info.Collision = result;

            if (info.Collision.Count > 0)
            {
                info.Standable = true;
                info.StandHeight = Math.Round(info.Collision.Max(b => b[4]), 4);
            }
        }

        private static List<double[]> Cubes(JToken t, Info info)
        {
            var list = new List<double[]>();
            IEnumerable<JToken> items = t is JArray a ? a : new[] { t };
            foreach (JToken it in items)
            {
                if (it is not JObject o) continue;
                double x1 = Num(o, "x1"), y1 = Num(o, "y1"), z1 = Num(o, "z1");
                double x2 = Num(o, "x2", 1), y2 = Num(o, "y2", 1), z2 = Num(o, "z2", 1);
                double rx = Num(o, "rotateX"), ry = Num(o, "rotateY"), rz = Num(o, "rotateZ");
                if (rx != 0 || ry != 0 || rz != 0)
                {
                    // RotatableCube.RotatedCopy turns about its origin, (0.5, 0.5, 0.5) unless given.
                    double[] origin = { 0.5, 0.5, 0.5 };
                    if (Get(o, "origin") is JObject og) origin = new[] { Num(og, "x", 0.5), Num(og, "y", 0.5), Num(og, "z", 0.5) };
                    double[,] m = Mat.Mul(Mat.Translate(origin[0], origin[1], origin[2]),
                                  Mat.Mul(Mat.RotXYZ(rx, ry, rz), Mat.Translate(-origin[0], -origin[1], -origin[2])));
                    var bb = Mat.Bounds(m, new[] { x1, y1, z1 }, new[] { x2, y2, z2 });
                    x1 = bb[0]; y1 = bb[1]; z1 = bb[2]; x2 = bb[3]; y2 = bb[4]; z2 = bb[5];
                }
                list.Add(new[] { R(x1), R(y1), R(z1), R(x2), R(y2), R(z2) });
            }
            return list;
        }

        private void ReadBehaviors(JObject j, Info info)
        {
            if (Get(j, "behaviors") is JArray bh)
            {
                foreach (JObject b in bh.OfType<JObject>())
                {
                    string name = Str(b, "name");
                    if (name == null) continue;
                    info.Behaviors.Add(name);
                    JObject props = Get(b, "properties") as JObject;
                    switch (name.ToLowerInvariant())
                    {
                        case "unstable":
                        {
                            var faces = (Get(props, "attachedToFaces") as JArray)?.Select(x => ((string)x).ToLowerInvariant()).ToList()
                                        ?? new List<string> { "down" };
                            Need(info, "attached through " + string.Join(" or ", faces) + " (behavior Unstable)", faces);
                            break;
                        }
                        case "unstablefalling":
                            info.Falls = true;
                            Need(info, "falls when nothing is under it (behavior UnstableFalling)", new List<string> { "down" });
                            break;
                        case "unstablerock":
                            Need(info, "may collapse when unsupported, with the world's rock instability setting on (behavior UnstableRock)", new List<string> { "down" });
                            break;
                        case "breakiffloating":
                            Need(info, "breaks when floating (behavior BreakIfFloating)", new List<string> { "down" });
                            break;
                        case "horizontalattachable":
                            // BlockBehaviorHorizontalAttachable reads the wall at pos + the code's last part.
                            Need(info, "hangs on the wall to its " + (LastFacing(info.Code) ?? "?") + " (behavior HorizontalAttachable)", OneFace(LastFacing(info.Code)));
                            break;
                        case "omniattachable":
                            Need(info, "attached to the face it was placed on (behavior OmniAttachable)", new List<string>());
                            break;
                        case "canattach":
                            // BlockBehaviorCanAttach: these sides take an attachment whatever SideSolid says (fences).
                            foreach (JToken s in (Get(props, "sides") as JArray) ?? new JArray())
                                if (s.Type == JTokenType.String) info.AttachSides.Add(((string)s).ToLowerInvariant());
                            break;
                        case "ladder":
                            // BlockBehaviorLadder checks the facing the code ends in.
                            Need(info, "needs a wall to its " + (LastFacing(info.Code) ?? "?") + " (behavior Ladder)", OneFace(LastFacing(info.Code)));
                            break;
                    }
                }
            }

            if (info.Class == "Block") return;
            if (!engineClasses.TryGetValue(info.Class, out JObject cls) || cls == null)
            {
                info.Unknown.Add("class " + info.Class + " is not registered by VSEssentials or VSSurvivalMod, so whether it breaks when unsupported is not known");
                return;
            }
            string breaker = (string)cls["breaksWhenUnsupported"];
            if (breaker == null) return;
            switch (breaker)
            {
                case "BlockRequireFertileGround":
                case "BlockSeaweed":
                case "BlockWaterLily":
                case "BlockBerryBush":
                case "BlockCactus":
                    if (info.Variant != null && info.Variant.TryGetValue("side", out string side) && Generator.Facing(side) != null)
                        Need(info, "attached to the block on its " + side + " side (" + breaker + ".CanPlantStay)", new List<string> { side });
                    else
                        Need(info, "needs suitable ground under it (" + breaker + ".CanPlantStay)", new List<string> { "down" });
                    break;
                case "BlockGroundAndSideAttachable":
                {
                    // pos + Opposite(orientation): "-up" stands on the block below, "-north" hangs on the wall to its south.
                    string orient = info.Variant != null && info.Variant.TryGetValue("orientation", out string o) ? o : null;
                    string face = Opposite(orient);
                    Need(info, "attached through " + (face ?? "?") + " (" + breaker + ")", OneFace(face));
                }
                    break;
                case "BlockLayered":
                case "BlockGroundStorage":
                case "BlockCoalPile":
                case "BlockFirewoodPile":
                case "BlockPeatPile":
                case "BlockPlankPile":
                case "BlockIngotPile":
                case "BlockPlatePile":
                case "BlockKnappingSurface":
                case "BlockClayForm":
                    Need(info, "needs a solid block under it (" + breaker + ".OnNeighbourBlockChange)", new List<string> { "down" });
                    break;
                default:
                    Need(info, "breaks when what holds it goes (" + breaker + ".OnNeighbourBlockChange)", new List<string>());
                    break;
            }
        }

        private static readonly string[] Facings = { "north", "east", "south", "west", "up", "down" };

        /// <summary>The facing a code ends in (Block.LastCodePart), or null.</summary>
        private static string LastFacing(string code)
        {
            string last = code.Substring(code.LastIndexOf('-') + 1).ToLowerInvariant();
            return Facings.Contains(last) ? last : null;
        }

        private static string Opposite(string f) => f switch
        {
            "north" => "south", "south" => "north", "east" => "west", "west" => "east", "up" => "down", "down" => "up", _ => null
        };

        /// <summary>One face, or none when it could not be read (the rule then accepts any solid neighbour).</summary>
        private static List<string> OneFace(string f) => f == null ? new List<string>() : new List<string> { f };

        private static void Need(Info info, string why, List<string> faces)
        {
            info.NeedsSupport = info.NeedsSupport == null ? why : info.NeedsSupport + "; " + why;
            foreach (string f in faces) if (!info.SupportFaces.Contains(f)) info.SupportFaces.Add(f);
        }

        // --- shape -----------------------------------------------------------------------

        private class ShapeResult
        {
            public double[] Box;
            public double Fill, TopFill, BottomFill;
            public bool AllPlanes;
            public string TopTextureKey, SideTextureKey;
            public Dictionary<string, string> ShapeTextures = new(StringComparer.OrdinalIgnoreCase);
            public string Error;
            public List<string> Notes = new();
        }

        private void ReadShape(JObject j, Info info)
        {
            string dt = info.DrawType.ToLowerInvariant();
            // These draw types never read the shape's elements: the tesselator draws a cube,
            // a liquid or crossed planes whatever the shape says.
            if (dt == "cube" || dt == "topsoil" || dt == "transparent")
            {
                SetCube(info);
                return;
            }
            if (dt == "liquid") { SetCube(info); info.Kind = "liquid"; return; }
            if (dt == "empty") { info.Box = new double[6]; info.Kind = "empty"; return; }
            if (dt.StartsWith("cross")) { info.Box = new double[] { 0, 0, 0, 16, 16, 16 }; info.Kind = "cross plant"; return; }
            if (dt.StartsWith("blocklayer_"))
            {
                int n = int.Parse(dt.Substring("blocklayer_".Length));
                info.Box = new double[] { 0, 0, 0, 16, 2 * n, 16 };
                info.Fill = info.BottomFill = 2.0 * n / 16;
                info.Kind = "layer";
                return;
            }
            if (dt == "surfacelayer") { info.Box = new double[] { 0, 0, 0, 16, 0, 16 }; info.Kind = "surface layer"; return; }

            JObject shape = Get(j, "shape") as JObject;
            if (shape == null || Str(shape, "base") == null)
            {
                // BlockType's constructor: Shape = game:block/basic/cube.
                shape = new JObject { ["base"] = "game:block/basic/cube" };
                if (info.HasBlockEntity)
                    info.Unknown.Add("no shape in its JSON, so the default cube was measured; its block entity (" + info.EntityClass
                        + ") may draw something else, so the box and fill may not be what is seen");
            }
            string baseCode = Str(shape, "base");
            info.Shape = baseCode;
            double rx = Num(shape, "rotateX"), ry = Num(shape, "rotateY"), rz = Num(shape, "rotateZ");
            double ox = Num(shape, "offsetX"), oy = Num(shape, "offsetY"), oz = Num(shape, "offsetZ");
            double scale = Num(shape, "scale", 1);
            if (rx != 0 || ry != 0 || rz != 0) info.ShapeRotation = new[] { rx, ry, rz };
            string[] selective = (Get(shape, "selectiveElements") as JArray)?.Select(x => (string)x).ToArray();
            string[] ignore = (Get(shape, "ignoreElements") as JArray)?.Select(x => (string)x).ToArray();
            if (Get(shape, "alternates") is JArray) info.Unknown.Add("the shape has alternates; the base shape was measured");
            if (Get(shape, "overlays") is JArray) info.Unknown.Add("the shape has overlays that were not measured");

            string key = string.Join("|", baseCode, rx, ry, rz, ox, oy, oz, scale,
                selective == null ? "" : string.Join(",", selective), ignore == null ? "" : string.Join(",", ignore));
            if (!shapeCache.TryGetValue(key, out ShapeResult sr))
            {
                sr = MeasureShape(baseCode, rx, ry, rz, ox, oy, oz, scale, selective, ignore);
                shapeCache[key] = sr;
            }
            if (sr.Error != null)
            {
                info.Unknown.Add(sr.Error);
                info.Kind = "unknown";
                return;
            }
            info.Unknown.AddRange(sr.Notes);
            info.Box = sr.Box;
            info.Fill = sr.Fill;
            info.TopFill = sr.TopFill;
            info.BottomFill = sr.BottomFill;
            info.Kind = sr.AllPlanes ? "cross plant" : null;
            shapeForTextures[info.Code] = sr;
        }

        private readonly Dictionary<string, ShapeResult> shapeForTextures = new(StringComparer.OrdinalIgnoreCase);

        private static void SetCube(Info info)
        {
            info.Box = new double[] { 0, 0, 0, 16, 16, 16 };
            info.Fill = info.TopFill = info.BottomFill = 1;
        }

        private ShapeResult MeasureShape(string baseCode, double rx, double ry, double rz, double ox, double oy, double oz,
            double scale, string[] selective, string[] ignore)
        {
            var sr = new ShapeResult();
            string file = AssetFile(baseCode, "shapes", ".json");
            if (file == null) { sr.Error = "shape " + baseCode + " was not found under assets/*/shapes"; return sr; }
            JObject sj = GameAssets.TryParseObject(file);
            if (sj == null) { sr.Error = "shape " + baseCode + " did not parse"; return sr; }
            if (Get(sj, "textures") is JObject st)
                foreach (JProperty p in st.Properties()) if (p.Value.Type == JTokenType.String) sr.ShapeTextures[p.Name] = (string)p.Value;

            // The whole-shape transform: rotate and scale about the block centre, then offset.
            double[,] root = Mat.Mul(Mat.Translate(0.5 + ox, 0.5 + oy, 0.5 + oz),
                             Mat.Mul(Mat.RotXYZ(rx, ry, rz),
                             Mat.Mul(Mat.Scale(scale, scale, scale), Mat.Translate(-0.5, -0.5, -0.5))));

            var boxes = new List<(double[,] M, double[,] Inv, double[] Size, double[] Bounds)>();
            double topY = double.MinValue, bestSide = -1;
            bool allPlanes = true, any = false;

            void Walk(JArray elements, double[,] parent, bool parentSelected)
            {
                if (elements == null) return;
                foreach (JObject e in elements.OfType<JObject>())
                {
                    string name = Str(e, "name") ?? "";
                    bool selected = parentSelected || selective == null || selective.Any(s => GameAssets.WildcardMatch(s, name));
                    if (ignore != null && ignore.Any(s => GameAssets.WildcardMatch(s, name))) continue;

                    double[] from = Vec(Get(e, "from")), to = Vec(Get(e, "to"));
                    double[] origin = Vec(Get(e, "rotationOrigin"));
                    if (from == null || to == null) continue;
                    origin ??= new double[3];
                    // ShapeElement.GetLocalTransformMatrix, animVersion 0, in block units.
                    double[,] local = Mat.Mul(Mat.Translate(origin[0] / 16, origin[1] / 16, origin[2] / 16),
                                      Mat.Mul(Mat.RotXYZ(Num(e, "rotationX"), Num(e, "rotationY"), Num(e, "rotationZ")),
                                      Mat.Mul(Mat.Scale(Num(e, "scaleX", 1), Num(e, "scaleY", 1), Num(e, "scaleZ", 1)),
                                              Mat.Translate((from[0] - origin[0]) / 16, (from[1] - origin[1]) / 16, (from[2] - origin[2]) / 16))));
                    double[,] world = Mat.Mul(parent, local);

                    if (selected && Visible(e))
                    {
                        var size = new[] { (to[0] - from[0]) / 16, (to[1] - from[1]) / 16, (to[2] - from[2]) / 16 };
                        var lo = new[] { Math.Min(0, size[0]), Math.Min(0, size[1]), Math.Min(0, size[2]) };
                        var hi = new[] { Math.Max(0, size[0]), Math.Max(0, size[1]), Math.Max(0, size[2]) };
                        double[] b = Mat.Bounds(world, lo, hi);
                        any = true;
                        bool plane = hi[0] - lo[0] < 0.001 || hi[1] - lo[1] < 0.001 || hi[2] - lo[2] < 0.001;
                        if (!plane) allPlanes = false;
                        boxes.Add((world, Mat.Invert(world), new[] { lo[0], lo[1], lo[2], hi[0], hi[1], hi[2] }, b));

                        if (Get(e, "faces") is JObject faces)
                        {
                            if (Get(faces, "up") is JObject up && b[4] > topY && FaceOn(up))
                            {
                                topY = b[4];
                                sr.TopTextureKey = TexKey(up) ?? sr.TopTextureKey;
                            }
                            double area = (b[3] - b[0]) * (b[4] - b[1]);
                            if (Get(faces, "north") is JObject north && area > bestSide && FaceOn(north))
                            {
                                bestSide = area;
                                sr.SideTextureKey = TexKey(north) ?? sr.SideTextureKey;
                            }
                        }
                    }
                    Walk(Get(e, "children") as JArray, world, selected);
                }
            }

            Walk(Get(sj, "elements") as JArray, root, false);
            if (!any) { sr.Error = "shape " + baseCode + " has no visible elements"; return sr; }

            double[] box = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
            foreach (var b in boxes)
            {
                for (int i = 0; i < 3; i++) box[i] = Math.Min(box[i], b.Bounds[i]);
                for (int i = 3; i < 6; i++) box[i] = Math.Max(box[i], b.Bounds[i]);
            }
            sr.Box = box.Select(v => Math.Round(v * 16, 3)).ToArray();
            sr.AllPlanes = allPlanes;

            // Voxel fill of the cell: each of the 16^3 voxel centres, tested against every
            // element through the element's inverse transform. Planes fill nothing.
            int filled = 0, top = 0, bottom = 0;
            for (int y = 0; y < 16; y++)
            for (int z = 0; z < 16; z++)
            for (int x = 0; x < 16; x++)
            {
                double px = (x + 0.5) / 16, py = (y + 0.5) / 16, pz = (z + 0.5) / 16;
                bool hit = false;
                foreach (var b in boxes)
                {
                    if (px < b.Bounds[0] || px > b.Bounds[3] || py < b.Bounds[1] || py > b.Bounds[4] || pz < b.Bounds[2] || pz > b.Bounds[5]) continue;
                    double[] l = Mat.Apply(b.Inv, px, py, pz);
                    const double eps = 1e-6;
                    if (l[0] >= b.Size[0] - eps && l[0] < b.Size[3] - eps
                        && l[1] >= b.Size[1] - eps && l[1] < b.Size[4] - eps
                        && l[2] >= b.Size[2] - eps && l[2] < b.Size[5] - eps
                        && b.Size[3] - b.Size[0] > 0.001 && b.Size[4] - b.Size[1] > 0.001 && b.Size[5] - b.Size[2] > 0.001)
                    {
                        hit = true;
                        break;
                    }
                }
                if (!hit) continue;
                filled++;
                if (y == 15) top++;
                if (y == 0) bottom++;
            }
            sr.Fill = Math.Round(filled / 4096.0, 4);
            sr.TopFill = Math.Round(top / 256.0, 4);
            sr.BottomFill = Math.Round(bottom / 256.0, 4);
            return sr;
        }

        private static bool Visible(JObject e)
        {
            if (Get(e, "faces") is not JObject faces) return false;
            return faces.Properties().Any(p => p.Value is JObject f && FaceOn(f));
        }

        private static bool FaceOn(JObject f) => !(Get(f, "enabled") is JToken en && en.Type == JTokenType.Boolean && !(bool)en);

        private static string TexKey(JObject face)
        {
            string t = Str(face, "texture");
            return t == null ? null : t.TrimStart('#');
        }

        // --- textures --------------------------------------------------------------------

        private void ReadTextures(JObject j, Info info)
        {
            var tex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Get(j, "textures") is JObject t)
            {
                foreach (JProperty p in t.Properties())
                {
                    string b = p.Value.Type == JTokenType.String ? (string)p.Value : Str(p.Value as JObject, "base");
                    if (b != null) tex[p.Name] = b;
                }
            }
            shapeForTextures.TryGetValue(info.Code, out ShapeResult sr);
            if (sr != null)
                foreach (var kv in sr.ShapeTextures) if (!tex.ContainsKey(kv.Key)) tex[kv.Key] = kv.Value;

            foreach (var kv in tex)
            {
                string f = AssetFile(kv.Value, "textures", ".png");
                if (f == null) info.Unknown.Add("texture " + kv.Key + " = " + kv.Value + " was not found");
                info.Textures[kv.Key] = f != null ? RelAsset(f) : null;
            }

            string Pick(params string[] keys)
            {
                foreach (string k in keys)
                    if (k != null && info.Textures.TryGetValue(k, out string v) && v != null) return v;
                return null;
            }

            string dt = info.DrawType.ToLowerInvariant();
            if (sr == null || dt == "cube" || dt == "topsoil" || dt == "transparent" || dt == "liquid")
            {
                info.TopTexture = Pick("up", "top", "verticals", "all", "specialSecondTexture");
                info.SideTexture = Pick("north", "side", "horizontals", "sides", "all");
            }
            else
            {
                info.TopTexture = Pick(sr.TopTextureKey, "all", "up", "top");
                info.SideTexture = Pick(sr.SideTextureKey, "all", "north", "side");
            }
            info.TopTexture ??= info.Textures.Values.FirstOrDefault(v => v != null);
            info.SideTexture ??= info.TopTexture;
        }

        // --- classification --------------------------------------------------------------

        private static void Classify(Info info)
        {
            double[] b = info.Box;
            if (info.Kind == null && info.Behaviors.Any(x => x.Equals("Door", StringComparison.OrdinalIgnoreCase))) info.Kind = "door";
            if (info.Kind == null && b != null)
            {
                double w = b[3] - b[0], h = b[4] - b[1], d = b[5] - b[2];
                bool fullXZ = w >= 15.99 && d >= 15.99;
                if (info.Fill >= 0.999 && b[0] <= 0.01 && b[1] <= 0.01 && b[2] <= 0.01 && b[3] >= 15.99 && b[4] >= 15.99 && b[5] >= 15.99)
                    info.Kind = h > 16.01 || w > 16.01 || d > 16.01 ? "full cube, overhanging" : "full cube";
                else if (fullXZ && h <= 4.01) info.Kind = "layer";
                else if (fullXZ && h < 15.99) info.Kind = "slab";
                else if (h > 16.01 && w <= 16.01 && d <= 16.01) info.Kind = "tall (more than one block)";
                else if (h >= 12 && w <= 8.01 && d <= 8.01) info.Kind = "post";
                else if (h >= 12 && Math.Min(w, d) <= 4.01 && Math.Max(w, d) >= 15.99) info.Kind = "thin panel";
                else if (w >= 15.99 && h >= 15.99 && d >= 15.99) info.Kind = "shaped, full size";
                else if (w <= 12 && h <= 12 && d <= 12) info.Kind = "small, item-like";
                else if (h <= 4.01) info.Kind = "low and flat";
                // Low and mostly empty: a scatter of boulders or stones, not a course.
                else if (h <= 8.01 && info.Fill < 0.25) info.Kind = "low and sparse";
                else info.Kind = "partial";
            }
            info.Kind ??= "unknown";

            bool allSolid = info.SideSolid.All(s => s);
            bool fullCollision = info.Collision.Count == 1 && info.Collision[0].SequenceEqual(new double[] { 0, 0, 0, 1, 1, 1 });
            info.FullSolidCube = (info.Kind == "full cube")
                && allSolid
                && fullCollision
                && info.Material != "Liquid" && info.Material != "Air";
        }

        // --- helpers ---------------------------------------------------------------------

        /// <summary>RegistryObjectType.solveByType, in place.</summary>
        public static void SolveByType(JToken json, string codePath, Dictionary<string, string> variant)
        {
            if (json is JObject o)
            {
                var remove = new List<string>();
                var add = new List<(string Key, JToken Value)>();
                foreach (JProperty p in o.Properties())
                {
                    if (!p.Name.EndsWith("byType", StringComparison.OrdinalIgnoreCase)) continue;
                    string key = p.Name.Substring(0, p.Name.Length - "byType".Length);
                    if (p.Value is JObject map)
                    {
                        foreach (JProperty m in map.Properties())
                        {
                            if (GameAssets.WildcardMatch(m.Name, codePath))
                            {
                                add.Add((key, m.Value.DeepClone()));
                                break;
                            }
                        }
                    }
                    remove.Add(p.Name);
                }
                foreach (string r in remove) o.Remove(r);
                foreach (var (key, value) in add)
                {
                    // Newtonsoft fills properties case-insensitively, so a ByType value lands
                    // on the plain key whatever its case.
                    JProperty existing = o.Properties().FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
                    if (existing != null && existing.Value is JObject eo && value is JObject vo) eo.Merge(vo);
                    else if (existing != null) existing.Value = value;
                    else o[key] = value;
                }
                foreach (JProperty p in o.Properties().ToList()) SolveByType(p.Value, codePath, variant);
                return;
            }
            if (json is JArray a)
            {
                foreach (JToken t in a) SolveByType(t, codePath, variant);
                return;
            }
            if (json is JValue v && v.Type == JTokenType.String)
            {
                string s = (string)v.Value;
                if (s.Contains('{')) v.Value = Fill(s, variant);
            }
        }

        /// <summary>RegistryObject.FillPlaceHolder: {group} becomes the variant's state.</summary>
        public static string Fill(string s, Dictionary<string, string> variant)
        {
            if (s == null || variant == null || !s.Contains('{')) return s;
            foreach (var kv in variant) s = s.Replace("{" + kv.Key + "}", kv.Value);
            return s;
        }

        /// <summary>
        /// An asset path as the file it names: domain "game" covers both the game and survival
        /// folders, which the engine merges into one domain. A trailing "*" picks the first
        /// file it matches, as the texture loader does for random alternates.
        /// </summary>
        public string AssetFile(string assetPath, string category, string ext)
        {
            if (string.IsNullOrEmpty(assetPath)) return null;
            string domain = null, path = assetPath;
            int c = assetPath.IndexOf(':');
            if (c >= 0) { domain = assetPath.Substring(0, c); path = assetPath.Substring(c + 1); }
            string[] dirs = domain == null || domain == "game" ? new[] { "survival", "game" } : new[] { domain };
            foreach (string d in dirs)
            {
                string rel = Path.Combine(game.AssetsRoot, d, category, path.Replace('/', Path.DirectorySeparatorChar));
                if (!rel.Contains('*'))
                {
                    string f = rel.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? rel : rel + ext;
                    if (File.Exists(f)) return f;
                    continue;
                }
                string dir = Path.GetDirectoryName(rel);
                if (!Directory.Exists(dir)) continue;
                string pattern = Path.GetFileName(rel);
                string hit = Directory.EnumerateFiles(dir, pattern.EndsWith(ext) ? pattern : pattern + ext)
                    .OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        private string RelAsset(string file) =>
            file == null ? null : Path.GetRelativePath(game.AssetsRoot, file).Replace('\\', '/');

        private static JToken Get(JObject o, string key) => Get(o, key, out _);

        private static JToken Get(JObject o, string key, out bool present)
        {
            present = false;
            if (o == null) return null;
            JProperty p = o.Properties().FirstOrDefault(x => x.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
            present = p != null;
            return p?.Value;
        }

        private static string Str(JObject o, string key)
        {
            JToken t = Get(o, key);
            return t?.Type == JTokenType.String ? (string)t : null;
        }

        private static double Num(JObject o, string key, double dflt = 0)
        {
            JToken t = Get(o, key);
            return t != null && (t.Type == JTokenType.Float || t.Type == JTokenType.Integer) ? (double)t : dflt;
        }

        private static double[] Vec(JToken t) =>
            t is JArray a && a.Count >= 3 ? new[] { (double)a[0], (double)a[1], (double)a[2] } : null;

        private static double R(double v) => Math.Round(v, 4);
    }

    /// <summary>4x4 matrices, row major, for M * (x, y, z, 1).</summary>
    internal static class Mat
    {
        public static double[,] Identity()
        {
            var m = new double[4, 4];
            for (int i = 0; i < 4; i++) m[i, i] = 1;
            return m;
        }

        public static double[,] Translate(double x, double y, double z)
        {
            var m = Identity();
            m[0, 3] = x; m[1, 3] = y; m[2, 3] = z;
            return m;
        }

        public static double[,] Scale(double x, double y, double z)
        {
            var m = Identity();
            m[0, 0] = x; m[1, 1] = y; m[2, 2] = z;
            return m;
        }

        /// <summary>Mat4f.RotateByXYZ: X, then Y, then Z, in degrees.</summary>
        public static double[,] RotXYZ(double dx, double dy, double dz)
        {
            double a = dx * Math.PI / 180, b = dy * Math.PI / 180, c = dz * Math.PI / 180;
            var rx = Identity(); rx[1, 1] = Math.Cos(a); rx[1, 2] = -Math.Sin(a); rx[2, 1] = Math.Sin(a); rx[2, 2] = Math.Cos(a);
            var ry = Identity(); ry[0, 0] = Math.Cos(b); ry[0, 2] = Math.Sin(b); ry[2, 0] = -Math.Sin(b); ry[2, 2] = Math.Cos(b);
            var rz = Identity(); rz[0, 0] = Math.Cos(c); rz[0, 1] = -Math.Sin(c); rz[1, 0] = Math.Sin(c); rz[1, 1] = Math.Cos(c);
            return Mul(rx, Mul(ry, rz));
        }

        public static double[,] Mul(double[,] a, double[,] b)
        {
            var r = new double[4, 4];
            for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
            {
                double s = 0;
                for (int k = 0; k < 4; k++) s += a[i, k] * b[k, j];
                r[i, j] = s;
            }
            return r;
        }

        public static double[] Apply(double[,] m, double x, double y, double z) => new[]
        {
            m[0, 0] * x + m[0, 1] * y + m[0, 2] * z + m[0, 3],
            m[1, 0] * x + m[1, 1] * y + m[1, 2] * z + m[1, 3],
            m[2, 0] * x + m[2, 1] * y + m[2, 2] * z + m[2, 3]
        };

        public static double[] Bounds(double[,] m, double[] lo, double[] hi)
        {
            double[] r = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
            for (int i = 0; i < 8; i++)
            {
                double[] p = Apply(m, (i & 1) == 0 ? lo[0] : hi[0], (i & 2) == 0 ? lo[1] : hi[1], (i & 4) == 0 ? lo[2] : hi[2]);
                for (int k = 0; k < 3; k++)
                {
                    r[k] = Math.Min(r[k], p[k]);
                    r[k + 3] = Math.Max(r[k + 3], p[k]);
                }
            }
            return r;
        }

        /// <summary>Inverse of an affine matrix (rotation, scale, translation).</summary>
        public static double[,] Invert(double[,] m)
        {
            double a = m[0, 0], b = m[0, 1], c = m[0, 2], d = m[1, 0], e = m[1, 1], f = m[1, 2], g = m[2, 0], h = m[2, 1], i = m[2, 2];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            var r = Identity();
            if (Math.Abs(det) < 1e-12)
            {
                // A zero scale: nothing to invert, and nothing it could fill. Leave it singular
                // so no voxel tests inside.
                for (int k = 0; k < 3; k++) r[k, 3] = double.NaN;
                return r;
            }
            double inv = 1 / det;
            r[0, 0] = (e * i - f * h) * inv; r[0, 1] = (c * h - b * i) * inv; r[0, 2] = (b * f - c * e) * inv;
            r[1, 0] = (f * g - d * i) * inv; r[1, 1] = (a * i - c * g) * inv; r[1, 2] = (c * d - a * f) * inv;
            r[2, 0] = (d * h - e * g) * inv; r[2, 1] = (b * g - a * h) * inv; r[2, 2] = (a * e - b * d) * inv;
            for (int k = 0; k < 3; k++)
                r[k, 3] = -(r[k, 0] * m[0, 3] + r[k, 1] * m[1, 3] + r[k, 2] * m[2, 3]);
            return r;
        }
    }
}
