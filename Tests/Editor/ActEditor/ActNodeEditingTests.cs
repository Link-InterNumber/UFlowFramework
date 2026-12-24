using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    [Serializable, ActNode("示例", "标记 Marker", Description = "Set a cue", Keywords = "Tag", PlayModeOnly = true)]
    public sealed class MarkerProbe : ActNode
    {
        [UnityEngine.Range(0, 10)] public int magnitude = 4;
        public string label = "mark";
        [SerializeField] private Vector3 _offset = Vector3.one;
        [NonSerialized] public int transient;
        [HideInInspector] public int hiddenFromInspector = 9;

        public Vector3 Offset => _offset;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        public override void Validate(ActNodeValidationContext context)
        {
            if (string.IsNullOrWhiteSpace(label))
            {
                context.Error("标记不能为空");
            }
        }

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable, ActNode("别的分类", "提示 Note", Description = "Second category node", Keywords = "second")]
    public sealed class OtherCategoryProbe : ActNode
    {
        public float weight = 1.5f;
        public bool enabled = true;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable, ActNode("示例", "校验 Probe", Description = "Reports custom validation", Keywords = "validate")]
    public sealed class ValidatedProbe : ActNode
    {
        public string key = "ok";
        public float amount = 1f;

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        public override void Validate(ActNodeValidationContext context)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                context.Error("key 不能为空");
            }

            if (amount < 0f)
            {
                context.Warning("amount 为负");
            }
        }

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable, ActNode("示例", "抛错 Throw", Keywords = "throws")]
    public sealed class ThrowingProbe : ActNode
    {
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        public override void Validate(ActNodeValidationContext context)
        {
            throw new InvalidOperationException("boom");
        }

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable]
    public abstract class BaseFieldsProbe : ActNode
    {
        public int inheritedValue = 5;
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable, ActNode("示例", "继承 Inherited", Keywords = "inherited")]
    public sealed class InheritedProbe : BaseFieldsProbe
    {
        public string own = "own";
    }

    [Serializable, ActNode("示例", "生命周期 Lifecycle", Keywords = "runtime, lifecycle")]
    public sealed class RuntimeProbe : ActNode
    {
        public float speedMultiplier = 1f;
        public int power = 3;
        public string tag = "probe";

        public ActNodeCompileContext LastContext { get; private set; }
        public int RuntimeCount { get; private set; }

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context)
        {
            LastContext = context;
            RuntimeCount++;
            return new RecordingRuntime(context, tag);
        }

        public sealed class RecordingRuntime : ActNodeRuntime
        {
            private readonly ActNodeCompileContext _context;
            private readonly string _tag;

            public RecordingRuntime(ActNodeCompileContext context, string tag)
            {
                _context = context;
                _tag = tag;
            }

            public ActNodeCompileContext Context => _context;
            public string Tag => _tag;
            public int PrepareCalls { get; private set; }
            public bool? PreparedResult { get; private set; }
            public int EnterCalls { get; private set; }
            public int TickCalls { get; private set; }
            public int ExitCalls { get; private set; }
            public int DisposeCalls { get; private set; }
            public List<string> Log { get; } = new List<string>();
            public readonly List<float> TickTimes = new List<float>();

            public override void Prepare(Action<bool> complete)
            {
                PrepareCalls++;
                Log.Add("Prepare");
                complete?.Invoke(true);
            }

            public override void OnEnter(float localTime)
            {
                EnterCalls++;
                Log.Add("Enter:" + localTime.ToString("0.##"));
            }

            public override void OnTick(float localTime)
            {
                TickCalls++;
                TickTimes.Add(localTime);
                Log.Add("Tick:" + localTime.ToString("0.##"));
            }

            public override void OnExit(float localTime)
            {
                ExitCalls++;
                Log.Add("Exit:" + localTime.ToString("0.##"));
            }

            public override void Dispose()
            {
                DisposeCalls++;
                Log.Add("Dispose");
            }
        }
    }

    [Serializable, ActNode("示例", "自定义 Custom", Keywords = "custom inspector")]
    [ActNodeInspector(typeof(CustomInspectorImpl))]
    public sealed class CustomInspectorProbe : ActNode
    {
        public int power = 3;
        public string note = "custom";

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    public sealed class CustomInspectorImpl : IActNodeCustomInspector
    {
        public VisualElement CreateInspector(ActNodeInspectorContext context)
        {
            var root = new VisualElement();
            root.name = "CustomInspectorProbeRoot";
            var label = new Label("CUSTOM-INSPECTOR");
            label.name = "CustomInspectorProbeLabel";
            root.Add(label);
            var power = context.FindField("power");
            if (power != null)
            {
                var field = new UnityEditor.UIElements.PropertyField(power, "Power (custom)");
                field.name = "CustomInspectorPowerField";
                UnityEditor.UIElements.BindingExtensions.BindProperty(field, power);
                root.Add(field);
            }

            return root;
        }
    }

    public sealed class InvalidInspectorImpl : IActNodeCustomInspector
    {
        public VisualElement CreateInspector(ActNodeInspectorContext context) => new Label("should not be used");
    }

    [Serializable, ActNode("示例", "无效绘制器 Broken")]
    [ActNodeInspector(typeof(InvalidInspectorTarget))]
    public sealed class BrokenInspectorProbe : ActNode
    {
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    // Deliberately does not implement IActNodeCustomInspector.
    public sealed class InvalidInspectorTarget { }

    [Serializable, ActNode("示例", "抽象")]
    public abstract class AbstractProbe : ActNode { }

    [Serializable, ActNode(" ", "分类无效")]
    public sealed class InvalidCategoryProbe : AbstractProbe
    {
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable, ActNode("示例", "   ")]
    public sealed class BlankDisplayNameProbe : ActNode
    {
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable, ActNode("示例", "无默认构造")]
    public sealed class NoDefaultCtorProbe : ActNode
    {
        public NoDefaultCtorProbe(int value)
        {
            Value = value;
        }

        public int Value { get; }

        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    [Serializable]
    public sealed class NoAttributeProbe : ActNode
    {
        public override ActNodeRuntime CreateRuntime(ActNodeCompileContext context) => new Runtime();

        private sealed class Runtime : ActNodeRuntime { }
    }

    public sealed class FakeAssetLoader : IAssetLoader
    {
        public int LoadCalls { get; private set; }
        public int index => 0;
        public bool spawned => false;
        public string tag { get; set; }
        public void Init() { }
        public void Deinit() { }
        public bool Release(string address) => true;
        public bool IsLoading(string address) => false;
        public bool IsAnyLoading() => false;

        public void LoadAsync<T>(string address, OnLoadSuccess<T> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            LoadCalls++;
        }

#if !UNITY_WEBGL
        public Task<T> LoadTask<T>(string address) where T : UnityEngine.Object => Task.FromResult<T>(null);
#endif
        public LoaderYieldInstruction<T> LoadAsYieldInstruction<T>(string address) where T : UnityEngine.Object => null;

        public void AsyncLoadNInstantiate(string address, OnLoadSuccess<GameObject> onSuccess,
            OnLoadFailed onFail = null)
        {
            LoadCalls++;
        }

        public void AsyncLoadNInstantiate(string address, Transform parent, OnLoadSuccess<GameObject> onSuccess,
            OnLoadFailed onFail = null)
        {
            LoadCalls++;
        }

        public void LoadAllAsync<T>(string label, OnLoadSuccess<IList<T>> onSuccess, OnLoadFailed onFail = null)
            where T : UnityEngine.Object
        {
            LoadCalls++;
        }

#if UNITY_EDITOR
        public IEnumerable<string> GetAllLoadedAssets() => Enumerable.Empty<string>();
#endif
    }

    public class ActNodeEditingTests
    {
        private ActAsset _asset;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearUndo(_asset);
            UnityEngine.Object.DestroyImmediate(_asset);
            ActNodeInspectorRegistry.Clear();
        }

        [Test]
        public void ActNodeAttribute_IsClassOnlyNonInheritedNonMultipleAndTrimsMetadata()
        {
            var usage = typeof(ActNodeAttribute).GetCustomAttribute<AttributeUsageAttribute>();
            Assert.That(usage, Is.Not.Null);
            Assert.That(usage.ValidOn, Is.EqualTo(AttributeTargets.Class));
            Assert.That(usage.Inherited, Is.False);
            Assert.That(usage.AllowMultiple, Is.False);

            var attribute = new ActNodeAttribute("  示例  ", "  显示名  ")
            {
                Description = "说明",
                Keywords = "k1 k2"
            };
            Assert.That(attribute.Category, Is.EqualTo("示例"));
            Assert.That(attribute.DisplayName, Is.EqualTo("显示名"));
            Assert.That(attribute.Description, Is.EqualTo("说明"));
            Assert.That(attribute.Keywords, Is.EqualTo("k1 k2"));
            Assert.That(attribute.PlayModeOnly, Is.False);

            var narrowed = new ActNodeAttribute(null, " ");
            Assert.That(narrowed.Category, Is.Null);
            Assert.That(narrowed.DisplayName, Is.Empty);
            Assert.That(narrowed.Description, Is.Null);
            Assert.That(narrowed.Keywords, Is.Null);
        }

        [Test]
        public void RuntimeContract_TypesLiveInUFlowAssemblyWithoutEditorReference()
        {
            var assembly = typeof(ActNode).Assembly;
            Assert.That(assembly.GetName().Name, Is.EqualTo("UFlow"));
            foreach (var type in new[]
                     {
                         typeof(ActNode), typeof(ActNodeAttribute), typeof(ActNodeRuntime), typeof(ActNodeCompileContext),
                         typeof(ActNodeValidationContext), typeof(ActProblem), typeof(ActProblemSeverity),
                         typeof(ActValidator), typeof(ActRunner), typeof(ActAsset), typeof(ActTrack)
                     })
            {
                Assert.That(type.Assembly, Is.SameAs(assembly), type.Name);
                Assert.That(type.Namespace, Is.EqualTo("PowerCellStudio.Act"), type.Name);
            }

            Assert.That(assembly.GetReferencedAssemblies().Any(reference => reference.Name == "UnityEditor"), Is.False,
                "Runtime UFlow assembly must not reference UnityEditor.");
        }

        [Test]
        public void CompileContext_ExposesTargetRunnerLoaderAndLengthStretchRate()
        {
            var target = new GameObject("ActNodeEditingTests_Target");
            var runner = target.AddComponent<ActRunner>();
            var loader = new FakeAssetLoader();
            var node = new RuntimeProbe { length = 2f, start = 1f, speedMultiplier = 2f };
            var problems = new List<ActProblem>();
            var validation = new ActNodeValidationContext(target, 2, 5, node, problems);
            var context = new ActNodeCompileContext(validation, runner, loader);
            try
            {
                Assert.That(context.Target, Is.SameAs(target));
                Assert.That(context.Runner, Is.SameAs(runner));
                Assert.That(context.Loader, Is.SameAs(loader));
                Assert.That(context.Node, Is.SameAs(node));
                Assert.That(context.TrackIndex, Is.EqualTo(2));
                Assert.That(context.NodeIndex, Is.EqualTo(5));
                Assert.That(context.Length, Is.EqualTo(2f));

                // speedMultiplier * naturalDuration / node.length
                Assert.That(context.GetPlaybackRate(3f, 2f), Is.EqualTo(3f), "2 * 3 / 2 = 3");
                Assert.That(context.GetPlaybackRate(3f), Is.EqualTo(1.5f), "Default multiplier 1: 1 * 3 / 2 = 1.5");
                Assert.That(context.GetPlaybackRate(3f, 1f), Is.EqualTo(1.5f), "1 * 3 / 2 = 1.5");
                Assert.That(context.GetPlaybackRate(4f, 0.5f), Is.EqualTo(1f), "0.5 * 4 / 2 = 1");
                Assert.That(context.GetPlaybackRate(0f), Is.Zero);
                Assert.That(context.GetPlaybackRate(-1f), Is.Zero);
                Assert.That(context.GetPlaybackRate(float.NaN), Is.Zero);
                Assert.That(context.GetPlaybackRate(float.PositiveInfinity), Is.Zero);
                node.length = 6f;
                Assert.That(context.GetPlaybackRate(3f, 1f), Is.EqualTo(0.5f), "Stretching to 6s halves the rate.");
                node.length = 1.5f;
                Assert.That(context.GetPlaybackRate(3f, 1f), Is.EqualTo(2f), "Compressing to 1.5s doubles the rate.");
                node.length = 2f;

                context.Error("运行时问题");
                context.Warning("运行时警告");
                Assert.That(problems, Has.Count.EqualTo(2));
                Assert.That(problems[0].Severity, Is.EqualTo(ActProblemSeverity.Error));
                Assert.That(problems[0].Message, Is.EqualTo("运行时问题"));
                Assert.That(problems[0].TrackIndex, Is.EqualTo(2));
                Assert.That(problems[0].NodeIndex, Is.EqualTo(5));
                Assert.That(problems[0].NodeId, Is.EqualTo(node.id));
                Assert.That(problems[1].Severity, Is.EqualTo(ActProblemSeverity.Warning));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void Runner_ProvidesLoaderInjectionSeamAndIsSinglePerGameObject()
        {
            var target = new GameObject("ActNodeEditingTests_Target");
            try
            {
                var runner = target.AddComponent<ActRunner>();
                var loader = new FakeAssetLoader();
                Assert.That(runner.AssetLoader, Is.Null);
                runner.SetAssetLoader(loader);
                Assert.That(runner.AssetLoader, Is.SameAs(loader));
                runner.SetAssetLoader(null);
                Assert.That(runner.AssetLoader, Is.Null);
                Assert.That(typeof(ActRunner).GetCustomAttribute<DisallowMultipleComponent>(), Is.Not.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void RuntimeFactory_CreatesIndependentPerSessionStateAndDefaultLifecycleCompletes()
        {
            var node = new RuntimeProbe { power = 7, tag = "tagged" };
            var problems = new List<ActProblem>();
            var validation = new ActNodeValidationContext(null, 0, 0, node, problems);
            var context = new ActNodeCompileContext(validation, null, null);
            Assert.That(context.Target, Is.Null);
            Assert.That(context.Runner, Is.Null);
            Assert.That(context.Loader, Is.Null);

            using var first = node.CreateRuntime(context);
            using var second = node.CreateRuntime(context);
            Assert.That(first, Is.Not.SameAs(second), "Each compile creates a fresh runtime state.");
            Assert.That(node.RuntimeCount, Is.EqualTo(2));
            Assert.That(node.LastContext, Is.SameAs(context));
            var recording = (RuntimeProbe.RecordingRuntime)first;
            Assert.That(recording.Tag, Is.EqualTo("tagged"));
            Assert.That(recording.Context, Is.SameAs(context));

            var results = new List<bool>();
            recording.Prepare(results.Add);
            Assert.That(recording.PrepareCalls, Is.EqualTo(1));
            Assert.That(results, Is.EqualTo(new[] { true }));
            recording.OnEnter(0f);
            recording.OnTick(0.25f);
            recording.OnTick(0.5f);
            recording.OnExit(0.5f);
            recording.Dispose();
            Assert.That(recording.EnterCalls, Is.EqualTo(1));
            Assert.That(recording.TickCalls, Is.EqualTo(2));
            Assert.That(recording.ExitCalls, Is.EqualTo(1));
            Assert.That(recording.DisposeCalls, Is.EqualTo(1));
            Assert.That(recording.TickTimes, Is.EqualTo(new[] { 0.25f, 0.5f }));
            Assert.That(recording.Log,
                Is.EqualTo(new[] { "Prepare", "Enter:0", "Tick:0.25", "Tick:0.5", "Exit:0.5", "Dispose" }));

            // Base runtime default: Prepare completes true, hooks are no-ops and safe with null callback.
            var plain = new PlainRuntime();
            var plainResults = new List<bool>();
            plain.Prepare(plainResults.Add);
            plain.Prepare(null);
            plain.OnEnter(0f);
            plain.OnTick(1f);
            plain.OnExit(1f);
            plain.Dispose();
            Assert.That(plainResults, Is.EqualTo(new[] { true }));

            // The data object is shared asset data: runtime creation must not change its serialized fields.
            Assert.That(node.start, Is.Zero);
            Assert.That(node.length, Is.EqualTo(ActNode.DefaultLength));
            Assert.That(node.power, Is.EqualTo(7));
            Assert.That(node.tag, Is.EqualTo("tagged"));
            Assert.That(node.speedMultiplier, Is.EqualTo(1f));
        }

        private sealed class PlainRuntime : ActNodeRuntime { }

        [Test]
        public void Validator_ReportsCustomErrorsAndWarningsWithLocation()
        {
            _asset.tracks[0].nodes.Add(new ValidatedProbe { id = "validated-1", key = "", amount = -2f });
            var problems = ActValidator.Validate(_asset);
            Assert.That(problems.Any(p => p.Severity == ActProblemSeverity.Error && p.Message == "key 不能为空" &&
                                          p.TrackIndex == 0 && p.NodeIndex == 0 && p.NodeId == "validated-1"), Is.True);
            Assert.That(problems.Any(p => p.Severity == ActProblemSeverity.Warning && p.Message == "amount 为负" &&
                                          p.TrackIndex == 0 && p.NodeIndex == 0 && p.NodeId == "validated-1"), Is.True);
        }

        [Test]
        public void Validator_FlagsStructuralProblemsAndSurvivesThrowingValidate()
        {
            var track = _asset.tracks[0];
            track.nodes.Add(new MarkerProbe { id = "a", label = "" });
            track.nodes.Add(null);
            track.nodes.Add(new MarkerProbe { id = "a", start = 0.5f });
            track.nodes.Add(new MarkerProbe { id = "bad-time", start = 5f, length = 0f });
            track.nodes.Add(new ThrowingProbe { id = "throw" });
            _asset.tracks.Add(null);
            _asset.tracks.Add(new ActTrack { name = "NoList", nodes = null });

            var issues = ActValidator.Validate(_asset);
            Assert.That(issues.Any(p => p.TrackIndex == 0 && p.NodeIndex == 0 && p.Message == "标记不能为空"), Is.True);
            Assert.That(issues.Any(p => p.TrackIndex == 0 && p.NodeIndex == 1 && p.Message.Contains("丢失")), Is.True);
            Assert.That(issues.Any(p => p.TrackIndex == 0 && p.NodeIndex == 2 && p.Message.Contains("重复")), Is.True);
            Assert.That(issues.Any(p => p.TrackIndex == 0 && p.NodeIndex == 2 && p.Message.Contains("重叠")), Is.True);
            Assert.That(issues.Any(p => p.TrackIndex == 0 && p.NodeIndex == 3 && p.Message.Contains("时长")), Is.True);
            Assert.That(issues.Any(p => p.TrackIndex == 0 && p.NodeIndex == 4 && p.Message.Contains("ThrowingProbe") &&
                                        p.Message.Contains("boom") && p.IsError), Is.True);
            Assert.That(issues.Any(p => p.TrackIndex == 1 && p.NodeIndex == -1 && p.Message.Contains("轨道引用丢失")), Is.True);
            Assert.That(issues.Any(p => p.TrackIndex == 2 && p.NodeIndex == -1 && p.Message.Contains("节点列表丢失")), Is.True);
            Assert.That(issues.Any(p => p.Message == "没有可校验的 Act"), Is.False);
            Assert.That(ActValidator.Validate(null).Single().Message, Is.EqualTo("没有可校验的 Act"));
        }

        [Test]
        public void Validator_AllowsTouchingEndpointsCrossTrackOverlapAndValidData()
        {
            _asset.tracks[0].nodes.Add(new OtherCategoryProbe { id = "a", start = 0f, length = 1f });
            _asset.tracks[0].nodes.Add(new OtherCategoryProbe { id = "b", start = 1f, length = 1f });
            _asset.tracks[0].nodes.Add(new OtherCategoryProbe { id = "c", start = 2f, length = 0.01f });
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            _asset.tracks[1].nodes.Add(new OtherCategoryProbe { id = "d", start = 0f, length = 2f });

            var problems = ActValidator.Validate(_asset);
            Assert.That(problems, Is.Empty, string.Join("; ", problems.Select(p => p.Message)));
        }

        [Test]
        public void Validator_RejectsOverlapsForBothNodesAndIgnoresMissingOnesForOverlap()
        {
            var track = _asset.tracks[0];
            track.nodes.Add(new OtherCategoryProbe { id = "a", start = 0f, length = 2f });
            track.nodes.Add(null);
            track.nodes.Add(new OtherCategoryProbe { id = "b", start = 1f, length = 0.5f });
            track.nodes.Add(new OtherCategoryProbe { id = "c", start = 1.2f, length = 10f });

            var issues = ActValidator.Validate(_asset);
            Assert.That(issues.Any(p => p.NodeIndex == 0 && p.Message.Contains("第 3 个节点") && p.Message.Contains("重叠")), Is.True);
            Assert.That(issues.Any(p => p.NodeIndex == 2 && p.Message.Contains("第 1 个节点") && p.Message.Contains("重叠")), Is.True);
            Assert.That(issues.Any(p => p.NodeIndex == 3 && p.Message.Contains("重叠")), Is.True);
        }

        [Test]
        public void SerializedFields_IncludePublicAndPrivateSerializedFieldsExceptSharedTimeAndId()
        {
            _asset.tracks[0].nodes.Add(new MarkerProbe());
            using var serialized = new SerializedObject(_asset);
            var property = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(property, Is.Not.Null);
            var fields = ActNodeProperties.Fields(property).ToList();
            var byName = fields.ToDictionary(p => p.name);

            Assert.That(byName.Keys, Is.EquivalentTo(new[] { "magnitude", "label", "_offset" }));
            Assert.That(byName.ContainsKey("id"), Is.False);
            Assert.That(byName.ContainsKey("start"), Is.False);
            Assert.That(byName.ContainsKey("length"), Is.False);
            Assert.That(byName.ContainsKey("transient"), Is.False);
            Assert.That(byName.ContainsKey("hiddenFromInspector"), Is.False);
            Assert.That(byName["magnitude"].propertyType, Is.EqualTo(SerializedPropertyType.Integer));
            Assert.That(byName["label"].propertyType, Is.EqualTo(SerializedPropertyType.String));
            Assert.That(byName["_offset"].propertyType, Is.EqualTo(SerializedPropertyType.Vector3));

            byName["magnitude"].intValue = 8;
            byName["label"].stringValue = "changed";
            byName["_offset"].vector3Value = new Vector3(1f, 2f, 3f);
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            var edited = (MarkerProbe)_asset.tracks[0].nodes[0];
            Assert.That(edited.magnitude, Is.EqualTo(8));
            Assert.That(edited.label, Is.EqualTo("changed"));
            Assert.That(edited.Offset, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(ActNodeProperties.Fields(property).Any(p => p.name == "transient"), Is.False);

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            var restored = (MarkerProbe)_asset.tracks[0].nodes[0];
            Assert.That(restored.magnitude, Is.EqualTo(4));
            Assert.That(restored.label, Is.EqualTo("mark"));
            Assert.That(restored.Offset, Is.EqualTo(Vector3.one));

            Undo.PerformRedo();
            var redone = (MarkerProbe)_asset.tracks[0].nodes[0];
            Assert.That(redone.magnitude, Is.EqualTo(8));
            Assert.That(redone.label, Is.EqualTo("changed"));
        }

        [Test]
        public void SerializedFields_IncludeInheritedFieldsAndNullPropertyYieldsNothing()
        {
            _asset.tracks[0].nodes.Add(new InheritedProbe());
            using var serialized = new SerializedObject(_asset);
            var property = ActNodeProperties.Find(serialized, 0, 0);
            var names = ActNodeProperties.Fields(property).Select(p => p.name).ToList();
            Assert.That(names, Is.EquivalentTo(new[] { "inheritedValue", "own" }));
            Assert.That(ActNodeProperties.Fields(null), Is.Empty);
            Assert.That(ActNodeProperties.Find(serialized, -1, 0), Is.Null);
            Assert.That(ActNodeProperties.Find(null, 0, 0), Is.Null);
        }

        [Test]
        public void TimeEdits_RejectInvalidInputAndOverlapBeforeAnyUndoOrAssetChange()
        {
            var track = _asset.tracks[0];
            track.nodes.Add(new MarkerProbe { id = "target" });
            track.nodes.Add(new MarkerProbe { id = "other", start = 2f });
            using var serialized = new SerializedObject(_asset);
            string Edit(float start, float length) => ActNodeProperties.EditTime(serialized, 0, 0, start, length);

            Assert.That(Edit(-1f, 1f), Does.Contain("非负"));
            Assert.That(Edit(1f, 0.009f), Does.Contain("0.01"));
            Assert.That(Edit(float.NaN, 1f), Is.Not.Null);
            Assert.That(Edit(1f, float.PositiveInfinity), Is.Not.Null);
            Assert.That(Edit(1f, float.NegativeInfinity), Is.Not.Null);
            Assert.That(Edit(1.1f, 1f), Does.Contain("重叠"));
            Assert.That(Edit(2f, 0.1f), Does.Contain("重叠"));
            Assert.That(track.nodes[0].start, Is.Zero);
            Assert.That(track.nodes[0].length, Is.EqualTo(1f));

            // Error paths neither changed the asset nor replaced the previous Undo step.
            Undo.PerformUndo();
            Assert.That(track.nodes[0].start, Is.Zero, "No Undo record may be left behind by rejected edits.");
            Assert.That(track.nodes[0].length, Is.EqualTo(1f));

            // Touching the neighbour's start is allowed; the minimum length of 0.01 is allowed.
            Assert.That(Edit(1f, 0.01f), Is.Null);
            Assert.That(track.nodes[0].start, Is.EqualTo(1f));
            Assert.That(track.nodes[0].length, Is.EqualTo(0.01f));
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(track.nodes[0].start, Is.Zero);
            Assert.That(track.nodes[0].length, Is.EqualTo(1f));
            Undo.PerformRedo();
            Assert.That(track.nodes[0].start, Is.EqualTo(1f));
            Assert.That(track.nodes[0].length, Is.EqualTo(0.01f));
        }

        [Test]
        public void TimeEdits_RejectBadIndicesWithoutThrowing()
        {
            using var serialized = new SerializedObject(_asset);
            Assert.That(ActNodeProperties.EditTime(serialized, 3, 0, 0f, 1f), Does.Contain("轨道"));
            Assert.That(ActNodeProperties.EditTime(serialized, 0, 4, 0f, 1f), Does.Contain("节点"));
            Assert.That(ActNodeProperties.EditTime(null, 0, 0, 0f, 1f), Does.Contain("轨道"));
            ActTimelineEdits.AddTrack(_asset);
            Assert.That(ActNodeProperties.EditTime(serialized, 1, 0, 0f, 1f), Does.Contain("节点"));
        }

        [Test]
        public void TrackEdits_AddRenameColorRemoveAreIndividuallyUndoableAndRedoable()
        {
            Undo.IncrementCurrentGroup();
            var newIndex = ActTimelineEdits.AddTrack(_asset);
            Assert.That(newIndex, Is.EqualTo(1));
            Assert.That(_asset.tracks.Count, Is.EqualTo(2));
            Assert.That(_asset.tracks[1].name, Is.EqualTo("Track 2"));
            var originalName = _asset.tracks[1].name;
            var originalColor = _asset.tracks[1].color;

            Undo.IncrementCurrentGroup();
            Assert.That(ActTimelineEdits.RenameTrack(_asset, 1, "  Impact  "), Is.True);
            Assert.That(_asset.tracks[1].name, Is.EqualTo("Impact"));
            Assert.That(ActTimelineEdits.RenameTrack(_asset, 1, "   "), Is.False, "Blank names are rejected.");
            Assert.That(_asset.tracks[1].name, Is.EqualTo("Impact"));
            Assert.That(ActTimelineEdits.RenameTrack(_asset, 1, "Impact"), Is.False, "Unchanged rename is a no-op.");

            Undo.IncrementCurrentGroup();
            Assert.That(ActTimelineEdits.SetTrackColor(_asset, 1, new Color(1f, 0f, 1f, 0.3f)), Is.True);
            Assert.That(_asset.tracks[1].color, Is.EqualTo(Color.magenta), "Track color is normalized opaque.");
            Assert.That(ActTimelineEdits.SetTrackColor(_asset, 1, Color.magenta), Is.False, "Unchanged color is a no-op.");

            Undo.IncrementCurrentGroup();
            _asset.tracks[1].nodes.Add(new MarkerProbe { id = "impact-node", start = 0.5f });
            Assert.That(ActTimelineEdits.RemoveTrack(_asset, 1), Is.True);
            Assert.That(_asset.tracks.Count, Is.EqualTo(1));
            Assert.That(ActTimelineEdits.RemoveTrack(_asset, 9), Is.False);
            Assert.That(ActTimelineEdits.RenameTrack(null, 0, "x"), Is.False);
            Assert.That(ActTimelineEdits.SetTrackColor(null, 0, Color.red), Is.False);
            Assert.That(ActTimelineEdits.AddTrack(null), Is.EqualTo(-1));

            Undo.PerformUndo();
            Assert.That(_asset.tracks.Count, Is.EqualTo(2));
            Assert.That(_asset.tracks[1].name, Is.EqualTo("Impact"));
            Assert.That(_asset.tracks[1].nodes.Count, Is.EqualTo(1));
            Assert.That(_asset.tracks[1].nodes[0].id, Is.EqualTo("impact-node"));
            Assert.That(_asset.tracks[1].color, Is.EqualTo(Color.magenta));

            Undo.PerformUndo();
            Assert.That(_asset.tracks[1].color, Is.EqualTo(originalColor));

            Undo.PerformUndo();
            Assert.That(_asset.tracks[1].name, Is.EqualTo(originalName));

            Undo.PerformUndo();
            Assert.That(_asset.tracks.Count, Is.EqualTo(1));

            Undo.PerformRedo();
            Assert.That(_asset.tracks.Count, Is.EqualTo(2));
        }

        [Test]
        public void Drop_MapsViewportScrollZoomRowHeightToTrackAndStart()
        {
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            var viewport = new Rect(100f, 70f, 500f, 100f);

            var plain = ActTimelineEdits.MapDrop(_asset, new Vector2(125f, 75f), viewport, Vector2.zero, 50f, 40f, 1f);
            Assert.That(plain.Allowed, Is.True, plain.Error);
            Assert.That(plain.TrackIndex, Is.EqualTo(0));
            Assert.That(plain.Start, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(plain.Length, Is.EqualTo(1f));

            var secondRow = ActTimelineEdits.MapDrop(_asset, new Vector2(125f, 115f), viewport, Vector2.zero, 50f, 40f, 1f);
            Assert.That(secondRow.Allowed, Is.True, secondRow.Error);
            Assert.That(secondRow.TrackIndex, Is.EqualTo(1));
            Assert.That(secondRow.Start, Is.EqualTo(0.5f).Within(1e-4f));

            // scroll = (25, 40): pointer at the viewport origin maps to local (25, 40) → track 1, start 0.5s.
            var scrolled = ActTimelineEdits.MapDrop(_asset, new Vector2(100f, 70f), viewport, new Vector2(25f, 40f), 50f, 40f, 1f);
            Assert.That(scrolled.Allowed, Is.True, scrolled.Error);
            Assert.That(scrolled.TrackIndex, Is.EqualTo(1));
            Assert.That(scrolled.Start, Is.EqualTo(0.5f).Within(1e-4f));

            // Zoom to 100 px/s: same pointer gives half the start time.
            var zoomed = ActTimelineEdits.MapDrop(_asset, new Vector2(125f, 75f), viewport, Vector2.zero, 100f, 40f, 1f);
            Assert.That(zoomed.Start, Is.EqualTo(0.25f).Within(1e-4f));
            Assert.That(zoomed.Allowed, Is.True, zoomed.Error);
        }

        [Test]
        public void Drop_RejectsBlankOutsideRowsInvalidZoomAndNegativeTime()
        {
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            var viewport = new Rect(100f, 70f, 500f, 100f);

            ActDrop Map(Vector2 pointer, Vector2 scroll, float pps = 100f, float rowHeight = 50f, float length = 1f) =>
                ActTimelineEdits.MapDrop(_asset, pointer, viewport, scroll, pps, rowHeight, length);

            var leftOutside = Map(new Vector2(99f, 75f), Vector2.zero);
            Assert.That(leftOutside.Allowed, Is.False);
            Assert.That(leftOutside.HasTrack, Is.False);
            Assert.That(leftOutside.Error, Is.Not.Null.And.Not.Empty);

            Assert.That(Map(new Vector2(101f, 69f), Vector2.zero).Allowed, Is.False, "Above the track area.");
            Assert.That(Map(new Vector2(610f, 75f), Vector2.zero).Allowed, Is.False, "Right of the viewport.");
            Assert.That(Map(new Vector2(100f, 70f), new Vector2(0f, 100f)).Allowed, Is.False, "Below all tracks.");

            var invalidZoom = Map(new Vector2(150f, 75f), Vector2.zero, 0f);
            Assert.That(invalidZoom.Allowed, Is.False);
            Assert.That(Map(new Vector2(150f, 75f), Vector2.zero, float.NaN).Allowed, Is.False);
            Assert.That(Map(new Vector2(150f, 75f), Vector2.zero, 100f, 0f).Allowed, Is.False);
            Assert.That(Map(new Vector2(float.NaN, 75f), Vector2.zero).Allowed, Is.False);
            Assert.That(ActTimelineEdits.MapDrop(null, new Vector2(150f, 75f), viewport, Vector2.zero, 100f, 50f, 1f).Allowed, Is.False);

            // Negative scroll makes the pointer land before t=0 on a valid row: rejected but still on that row.
            var negativeStart = Map(new Vector2(100f, 75f), new Vector2(-20f, 0f));
            Assert.That(negativeStart.Allowed, Is.False);
            Assert.That(negativeStart.HasTrack, Is.True);
            Assert.That(negativeStart.TrackIndex, Is.EqualTo(0));
            Assert.That(negativeStart.Error, Does.Contain("非负"));
        }

        [Test]
        public void Drop_RejectsTooShortAndOverlappingIntervalsButAllowsTouchingEndpoints()
        {
            _asset.tracks[0].nodes.Add(new MarkerProbe { id = "existing", start = 2f, length = 1f });
            var viewport = new Rect(0f, 0f, 800f, 100f);

            ActDrop Map(float start, float length = 1f) =>
                ActTimelineEdits.MapDrop(_asset, new Vector2(start * 100f, 10f), viewport, Vector2.zero, 100f, 50f, length);

            var tooShort = Map(0f, 0.009f);
            Assert.That(tooShort.Allowed, Is.False);
            Assert.That(tooShort.HasTrack, Is.True);
            Assert.That(tooShort.Error, Does.Contain("0.01"));
            Assert.That(Map(0f, float.NaN).Allowed, Is.False);

            var overlapping = Map(2.5f);
            Assert.That(overlapping.Allowed, Is.False);
            Assert.That(overlapping.TrackIndex, Is.EqualTo(0));
            Assert.That(overlapping.Error, Does.Contain("重叠"));

            Assert.That(Map(1.1f).Allowed, Is.False, "End 2.1 overlaps existing [2,3).");
            Assert.That(Map(1.9f).Allowed, Is.False, "Start 1.9 overlaps existing [2,3).");
            Assert.That(Map(1f).Allowed, Is.True, "Touching the existing start is allowed.");
            Assert.That(Map(3f).Allowed, Is.True, "Touching the existing end is allowed.");
            Assert.That(Map(0f).Allowed, Is.True);
            Assert.That(_asset.tracks[0].nodes.Count, Is.EqualTo(1), "Mapping never mutates the asset.");
        }

        [Test]
        public void Drop_OptionalSnapStepRoundsStartToGridAndClampsAtZero()
        {
            var viewport = new Rect(100f, 0f, 800f, 50f);
            ActDrop Snap(float localX) =>
                ActTimelineEdits.MapDrop(_asset, new Vector2(100f + localX, 10f), viewport, Vector2.zero, 100f, 50f, 1f, 0.1f);

            Assert.That(Snap(37f).Start, Is.EqualTo(0.4f).Within(1e-4f));
            Assert.That(Snap(34f).Start, Is.EqualTo(0.3f).Within(1e-4f));
            Assert.That(Snap(54f).Start, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(Snap(3f).Start, Is.EqualTo(0f), "Snapping never produces a negative start.");
        }

        [Test]
        public void Drop_InsertCreatesUniqueIdInCorrectTrackAndUndoRedo()
        {
            _asset.tracks.Add(ActTrack.CreateDefault(2));
            var existing = new MarkerProbe { id = "existing-id", start = 2f, length = 1f };
            _asset.tracks[1].nodes.Add(existing);
            var viewport = new Rect(100f, 70f, 500f, 100f);
            var drop = ActTimelineEdits.MapDrop(_asset, new Vector2(100f, 72f), viewport, new Vector2(100f, 50f), 100f, 50f, 1f);
            Assert.That(drop.Allowed, Is.True, drop.Error);
            Assert.That(drop.TrackIndex, Is.EqualTo(1));
            Assert.That(drop.Start, Is.EqualTo(1f));

            var node = new MarkerProbe { id = "existing-id" }; // TryInsert must always assign a fresh unique id.
            Assert.That(ActTimelineEdits.TryInsert(_asset, drop, node, out var error), Is.True, error);
            Assert.That(_asset.tracks[0].nodes, Is.Empty);
            Assert.That(_asset.tracks[1].nodes, Has.Count.EqualTo(2));
            Assert.That(_asset.tracks[1].nodes[1], Is.SameAs(node));
            Assert.That(node.start, Is.EqualTo(1f));
            Assert.That(node.id, Is.Not.EqualTo("existing-id"));
            Assert.That(node.id, Is.Not.EqualTo(existing.id));
            Assert.That(Guid.TryParse(node.id, out _), Is.True);

            // Reinserting the same node instance is rejected (no duplicate membership, no second Undo).
            Assert.That(ActTimelineEdits.TryInsert(_asset, drop, node, out error), Is.False);
            Assert.That(_asset.tracks[1].nodes, Has.Count.EqualTo(2));

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_asset.tracks[1].nodes, Has.Count.EqualTo(1));
            Assert.That(_asset.tracks[1].nodes[0], Is.SameAs(existing));

            Undo.PerformRedo();
            Assert.That(_asset.tracks[1].nodes, Has.Count.EqualTo(2));
            Assert.That(_asset.tracks[1].nodes[1].id, Is.EqualTo(node.id));
            Assert.That(_asset.tracks[1].nodes[1].start, Is.EqualTo(1f));
        }

        [Test]
        public void Drop_InsertRejectsInvalidBlankStaleAndAlreadyAttachedNodesWithoutChangingAsset()
        {
            _asset.tracks[0].nodes.Add(new MarkerProbe { id = "a", start = 1f, length = 1f });
            var viewport = new Rect(0f, 0f, 500f, 50f);
            var overlapping = ActTimelineEdits.MapDrop(_asset, new Vector2(120f, 10f), viewport, Vector2.zero, 100f, 50f, 1f);
            Assert.That(overlapping.Allowed, Is.False);

            var blocked = new MarkerProbe { id = "blocked" };
            Assert.That(ActTimelineEdits.TryInsert(_asset, overlapping, blocked, out var error), Is.False);
            Assert.That(error, Does.Contain("重叠"));
            Assert.That(_asset.tracks[0].nodes, Has.Count.EqualTo(1));
            Assert.That(blocked.id, Is.EqualTo("blocked"), "Rejected insert leaves the node untouched.");
            Assert.That(blocked.start, Is.Zero);

            var blank = ActTimelineEdits.MapDrop(_asset, new Vector2(800f, 10f), viewport, Vector2.zero, 100f, 50f, 1f);
            Assert.That(blank.Allowed, Is.False);
            Assert.That(ActTimelineEdits.TryInsert(_asset, blank, new MarkerProbe(), out error), Is.False);
            Assert.That(_asset.tracks[0].nodes, Has.Count.EqualTo(1));
            Assert.That(ActTimelineEdits.TryInsert(_asset, blank, null, out error), Is.False);
            Assert.That(ActTimelineEdits.TryInsert(null, blank, new MarkerProbe(), out error), Is.False);

            // Stale drop: it was valid when mapped, but the track gained an overlapping node before release.
            var stale = ActTimelineEdits.MapDrop(_asset, new Vector2(350f, 10f), viewport, Vector2.zero, 100f, 50f, 1f);
            Assert.That(stale.Allowed, Is.True, stale.Error);
            _asset.tracks[0].nodes.Add(new MarkerProbe { id = "later", start = 3.2f, length = 0.5f });
            Assert.That(ActTimelineEdits.TryInsert(_asset, stale, new MarkerProbe(), out error), Is.False);
            Assert.That(error, Does.Contain("重叠"));
            Assert.That(_asset.tracks[0].nodes, Has.Count.EqualTo(2));
        }

        [Test]
        public void TimelineHitTest_ResolvesRowAndTimeToTopmostNode()
        {
            _asset.tracks[0].nodes.Add(new MarkerProbe { id = "a", start = 0f, length = 2f });
            _asset.tracks[0].nodes.Add(new MarkerProbe { id = "b", start = 0.5f, length = 1f });
            _asset.tracks[0].nodes.Add(null);
            _asset.tracks.Add(ActTrack.CreateDefault(2));

            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(150f, 20f), 46f, 100f, out var track, out var node), Is.True);
            Assert.That(track, Is.EqualTo(0));
            Assert.That(node, Is.EqualTo(1), "Topmost (last painted) overlapping block wins.");
            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(150f, 60f), 46f, 100f, out _, out _), Is.False,
                "Empty second track.");
            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(250f, 20f), 46f, 100f, out _, out _), Is.False);
            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(250f, 110f), 46f, 100f, out _, out _), Is.False,
                "Outside rows.");
            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(150f, -1f), 46f, 100f, out _, out _), Is.False);
            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(150f, 20f), 0f, 100f, out _, out _), Is.False);
            Assert.That(ActTimelineEdits.TryHitNode(null, new Vector2(150f, 20f), 46f, 100f, out _, out _), Is.False);
        }

        [Test]
        public void TimelineHitTest_AllowsClickingTinyBlocksWithMinimumWidth()
        {
            _asset.tracks[0].nodes.Add(new MarkerProbe { id = "tiny", start = 1f, length = 0.01f });
            // 0.01s at 100px/s is 1px wide; the minimum block width keeps it clickable around its start.
            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(104f, 10f), 46f, 100f, out var track, out var node,
                minBlockWidth: 8f), Is.True);
            Assert.That(track, Is.EqualTo(0));
            Assert.That(node, Is.EqualTo(0));
            Assert.That(ActTimelineEdits.TryHitNode(_asset, new Vector2(120f, 10f), 46f, 100f, out _, out _), Is.False);
        }

        [Test]
        public void Registry_DiscoversOnlyValidTaggedConcreteNodesAndCombinesCategoryWithText()
        {
            var descriptor = ActNodeRegistry.Find(typeof(MarkerProbe));
            Assert.That(descriptor, Is.Not.Null);
            Assert.That(descriptor.NodeType, Is.EqualTo(typeof(MarkerProbe)));
            Assert.That(descriptor.DisplayName, Is.EqualTo("标记 Marker"));
            Assert.That(descriptor.Category, Is.EqualTo("示例"));
            Assert.That(descriptor.Description, Is.EqualTo("Set a cue"));
            Assert.That(descriptor.Keywords, Is.EqualTo("Tag"));
            Assert.That(descriptor.PlayModeOnly, Is.True);
            Assert.That(descriptor.TypeName, Does.Contain("MarkerProbe"));
            Assert.That(ActNodeRegistry.Find<MarkerProbe>(), Is.SameAs(descriptor));

            // Untagged, abstract, blank metadata and non-default-constructible types are not listed.
            Assert.That(ActNodeRegistry.Find(typeof(AbstractProbe)), Is.Null);
            Assert.That(ActNodeRegistry.Find(typeof(InvalidCategoryProbe)), Is.Null);
            Assert.That(ActNodeRegistry.Find(typeof(BlankDisplayNameProbe)), Is.Null);
            Assert.That(ActNodeRegistry.Find(typeof(NoDefaultCtorProbe)), Is.Null);
            Assert.That(ActNodeRegistry.Find(typeof(NoAttributeProbe)), Is.Null);
            Assert.That(ActNodeRegistry.Find(typeof(ActNodeSerializationProbe)), Is.Null);
            Assert.That(ActNodeRegistry.All.Any(d => d.NodeType == typeof(BaseFieldsProbe)), Is.False);
            Assert.That(ActNodeRegistry.Find(typeof(InheritedProbe)), Is.Not.Null, "Concrete tagged subclass of an abstract helper is listed.");
            Assert.That(ActNodeRegistry.Find(typeof(CustomInspectorProbe)), Is.Not.Null);
            Assert.That(ActNodeRegistry.Find(typeof(BrokenInspectorProbe)), Is.Not.Null, "A broken inspector must not remove the node from the library.");
            Assert.That(ActNodeRegistry.Find(typeof(OtherCategoryProbe)).PlayModeOnly, Is.False);
            Assert.That(ActNodeRegistry.Find(null), Is.Null);
            Assert.That(ActNodeRegistry.Find(typeof(string)), Is.Null);

            // Categories are distinct and ordinal sorted; a new node's new category appears without touching UI code.
            Assert.That(ActNodeRegistry.Categories, Is.Ordered.Using<string>(StringComparer.Ordinal));
            Assert.That(ActNodeRegistry.Categories, Is.EqualTo(ActNodeRegistry.Categories.Distinct().OrderBy(c => c, StringComparer.Ordinal)));
            Assert.That(ActNodeRegistry.Categories, Does.Contain("示例"));
            Assert.That(ActNodeRegistry.Categories, Does.Contain("别的分类"));
            Assert.That(ActNodeRegistry.Categories, Does.Not.Contain(" "));

            // Search is case-insensitive across display name, category, description, keywords and full type name.
            foreach (var query in new[] { "", "  ", "示例", "标记", "CUE", "tag", "markerprobe", "MarkerProbe" })
            {
                Assert.That(ActNodeRegistry.Search("示例", query).Contains(descriptor), Is.True, "Should match under category: " + query);
            }

            // Category and text are AND-combined; whitespace around the query is trimmed.
            Assert.That(ActNodeRegistry.Search("别的分类", "tag").Contains(descriptor), Is.False);
            Assert.That(ActNodeRegistry.Search("示例", "second").Contains(descriptor), Is.False);
            Assert.That(ActNodeRegistry.Search("别的分类", "  second  ").Select(d => d.NodeType), Does.Contain(typeof(OtherCategoryProbe)));
            Assert.That(ActNodeRegistry.Search(null, "second").Select(d => d.NodeType), Does.Contain(typeof(OtherCategoryProbe)));
            Assert.That(ActNodeRegistry.Search(null, "").Count(), Is.EqualTo(ActNodeRegistry.All.Count));
            Assert.That(ActNodeRegistry.Search("示例", "missing-keyword-29751"), Is.Empty);
            Assert.That(ActNodeRegistry.Search("不存在的分类", ""), Is.Empty);

            // Descriptor instantiates fresh nodes preserving declared defaults; ids differ.
            var first = descriptor.CreateNode();
            var second = descriptor.CreateNode();
            Assert.That(first, Is.TypeOf<MarkerProbe>());
            Assert.That(first, Is.Not.SameAs(second));
            Assert.That(((MarkerProbe)first).magnitude, Is.EqualTo(4));
            Assert.That(first.id, Is.Not.EqualTo(second.id));
        }

        [Test]
        public void CustomInspectorRegistry_ResolvesAttributeRegistrationsAndFallsBackOnInvalidOnes()
        {
            var attributeInspector = ActNodeInspectorRegistry.Resolve(typeof(CustomInspectorProbe));
            Assert.That(attributeInspector, Is.TypeOf<CustomInspectorImpl>());
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(MarkerProbe)), Is.Null);
            Assert.That(ActNodeInspectorRegistry.Resolve(null), Is.Null);

            // Broken attribute target resolves to null with a diagnostic (no Console log) so the panel can
            // show the fallback note and render auto fields.
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(BrokenInspectorProbe)), Is.Null);
            Assert.That(ActNodeInspectorRegistry.TryResolve(typeof(BrokenInspectorProbe), out var broken, out var brokenError), Is.False);
            Assert.That(broken, Is.Null);
            Assert.That(brokenError, Does.Contain("InvalidInspectorTarget"));
            Assert.That(ActNodeInspectorRegistry.TryResolve(typeof(MarkerProbe), out var plainInspector, out var plainError), Is.True);
            Assert.That(plainInspector, Is.Null);
            Assert.That(plainError, Is.Null);
            Assert.That(ActNodeInspectorRegistry.TryResolve(null, out var nullInspector, out var nullError), Is.True);
            Assert.That(nullInspector, Is.Null);
            Assert.That(nullError, Is.Null);
            Assert.That(ActNodeInspectorRegistry.TryResolve(typeof(CustomInspectorProbe), out var resolved, out var resolvedError), Is.True);
            Assert.That(resolved, Is.TypeOf<CustomInspectorImpl>());
            Assert.That(resolvedError, Is.Null);

            // Explicit registration (for runtime-assembly nodes that cannot reference the editor attribute).
            VisualElement captured = null;
            ActNodeInspectorRegistry.Register(typeof(MarkerProbe), context =>
            {
                captured = new Label("explicit");
                return captured;
            });
            var explicitInspector = ActNodeInspectorRegistry.Resolve(typeof(MarkerProbe));
            Assert.That(explicitInspector, Is.Not.Null);
            Assert.That(explicitInspector, Is.Not.TypeOf<CustomInspectorImpl>());
            using var serialized = new SerializedObject(_asset);
            _asset.tracks[0].nodes.Add(new MarkerProbe());
            serialized.Update();
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            var node = (MarkerProbe)_asset.tracks[0].nodes[0];
            var element = explicitInspector.CreateInspector(new ActNodeInspectorContext(serialized, nodeProperty, node,
                ActNodeRegistry.Find(typeof(MarkerProbe))));
            Assert.That(element, Is.SameAs(captured));

            Assert.That(ActNodeInspectorRegistry.Unregister(typeof(MarkerProbe)), Is.True);
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(MarkerProbe)), Is.Null);
            Assert.That(ActNodeInspectorRegistry.Unregister(typeof(MarkerProbe)), Is.False);
            Assert.That(ActNodeInspectorRegistry.Unregister(null), Is.False);
        }

        [Test]
        public void CustomInspectorContext_GivesAccessToNodeFieldsAndPlayOnlyMetadata()
        {
            _asset.tracks[0].nodes.Add(new CustomInspectorProbe { power = 11 });
            using var serialized = new SerializedObject(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            var node = (CustomInspectorProbe)_asset.tracks[0].nodes[0];
            var descriptor = ActNodeRegistry.Find(typeof(CustomInspectorProbe));
            var context = new ActNodeInspectorContext(serialized, nodeProperty, node, descriptor);
            Assert.That(context.SerializedObject, Is.SameAs(serialized));
            Assert.That(context.NodeProperty, Is.SameAs(nodeProperty));
            Assert.That(context.Node, Is.SameAs(node));
            Assert.That(context.Descriptor, Is.SameAs(descriptor));
            Assert.That(context.PlayModeOnly, Is.False);
            Assert.That(context.FindField("power").intValue, Is.EqualTo(11));
            Assert.That(context.FindField("missing-field"), Is.Null);
            Assert.That(context.FindField(null), Is.Null);

            var inspector = ActNodeInspectorRegistry.Resolve(typeof(CustomInspectorProbe));
            var element = inspector.CreateInspector(context);
            Assert.That(element.name, Is.EqualTo("CustomInspectorProbeRoot"));
            Assert.That(element.Q<Label>("CustomInspectorProbeLabel").text, Is.EqualTo("CUSTOM-INSPECTOR"));
            Assert.That(element.Q<UnityEditor.UIElements.PropertyField>("CustomInspectorPowerField"), Is.Not.Null);
        }
    }
}
