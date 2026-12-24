using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// Ticket 11 自定义节点指南示例（<see cref="ActGuideLightNode"/>，与 docs/act-editor-guide.md 的代码块一致）的自动化验证：
    ///  - 无需改编辑器/注册表代码，重新编译后自动进入节点库（分类、显示名、描述、关键词、搜索）；
    ///  - 可被拖入/实例化并作为普通 ActAsset 的 SerializeReference 节点序列化、经 Runner 真实执行（Restore / Keep / Loop）；
    ///  - 缺少目标组件 / 非有限数值通过 Validate 报节点范围 Error，只禁用并跳过该节点（不阻塞其余节点）；
    ///  - 没有自定义绘制器时属性面板自动出现全部公开字段（PropertyField 自动字段），且字段编辑走 SerializedProperty/Undo。
    /// </summary>
    public class ActGuideExampleNodeTests : ActRuntimeTestBase
    {
        private ActAsset _asset;
        private Light _light;
        private readonly List<ActAsset> _tempAssets = new List<ActAsset>();

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            _light = Target.AddComponent<Light>();
            _light.intensity = 2f;
        }

        [TearDown]
        public void TearDown()
        {
            for (var i = 0; i < _tempAssets.Count; i++)
            {
                if (_tempAssets[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_tempAssets[i]);
                }
            }

            _tempAssets.Clear();
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }
        }

        private static ActTrack AddGuideTrack(ActAsset asset, params ActNode[] nodes)
        {
            var track = ActTrack.CreateDefault(asset.tracks.Count + 1);
            track.nodes.AddRange(nodes);
            asset.tracks.Add(track);
            return track;
        }

        private static string Describe(IReadOnlyList<ActProblem> problems)
        {
            var parts = new List<string>();
            for (var i = 0; i < problems.Count; i++)
            {
                parts.Add((problems[i].IsError ? "Error" : "Warning") + " T" + problems[i].TrackIndex + " N" +
                          problems[i].NodeIndex + ": " + problems[i].Message);
            }

            return string.Join(" | ", parts);
        }

        // ---------------------------------------------------------------- 1. 节点库发现

        [Test]
        public void GuideExample_IsDiscoveredInNodeLibrary_WithMetadataAndSearch_WithoutEditorChanges()
        {
            var descriptor = ActNodeRegistry.Find(typeof(ActGuideLightNode));
            Assert.That(descriptor, Is.Not.Null, "A new [ActNode] class in a referenced runtime/test assembly must be discovered automatically.");
            Assert.That(descriptor.Category, Is.EqualTo("示例"));
            Assert.That(descriptor.DisplayName, Is.EqualTo("灯光强度"));
            Assert.That(descriptor.Description, Does.Contain("Light.intensity"));
            Assert.That(descriptor.Keywords, Does.Contain("guide"));
            Assert.That(descriptor.PlayModeOnly, Is.False, "The example executes in EditMode preview and Play mode alike.");
            Assert.That(descriptor.PlayModePreviewMarker, Is.Null);
            Assert.That(descriptor.TypeName, Does.Contain("ActGuideLightNode"));

            Assert.That(ActNodeRegistry.All.Contains(descriptor), Is.True);
            Assert.That(ActNodeRegistry.Categories, Does.Contain("示例"));
            Assert.That(ActNodeRegistry.Categories, Is.Ordered.Using<string>(StringComparer.Ordinal));
            Assert.That(ActNodeRegistry.Search("示例", "guide").Contains(descriptor), Is.True);
            Assert.That(ActNodeRegistry.Search("示例", "灯光").Contains(descriptor), Is.True);
            Assert.That(ActNodeRegistry.Search(null, "actguidelightnode").Contains(descriptor), Is.True);
            Assert.That(ActNodeRegistry.Search("示例", "light").Contains(descriptor), Is.True);
            Assert.That(ActNodeRegistry.Search("属性", "灯光").Contains(descriptor), Is.False, "Category and text are AND-combined.");

            var created = descriptor.CreateNode();
            Assert.That(created, Is.TypeOf<ActGuideLightNode>());
            var node = (ActGuideLightNode)created;
            Assert.That(node.fromIntensity, Is.EqualTo(0f));
            Assert.That(node.toIntensity, Is.EqualTo(2f));
            Assert.That(node.keepOnExit, Is.False);
            Assert.That(node.id, Is.Not.Null.And.Not.Empty);
            Assert.That(created, Is.Not.SameAs(descriptor.CreateNode()), "CreateNode returns a fresh instance per drag.");
        }

        // ---------------------------------------------------------------- 2. 校验

        [Test]
        public void GuideExample_Validate_ReportsMissingComponentAndNonFiniteValues_WithoutTargetIsQuiet()
        {
            var node = new ActGuideLightNode { id = "guide-validate", start = 0f, length = 0.5f };

            // No target: editor-side validation must not report target-dependent errors.
            var withoutTarget = ActValidator.Validate(_assetWith(node));
            Assert.That(withoutTarget, Is.Empty, Describe(withoutTarget));

            // With target: valid values pass.
            var ok = ActValidator.Validate(_assetWith(node), Target);
            Assert.That(ok.FindAll(p => p.IsError), Is.Empty, Describe(ok));

            // Non-finite values are located errors.
            var bad = new ActGuideLightNode { id = "guide-bad", start = 0f, length = 0.5f, fromIntensity = float.NaN };
            var badProblems = ActValidator.Validate(_assetWith(bad), Target);
            Assert.That(badProblems.Any(p => p.IsError && p.NodeId == "guide-bad" && p.Message.Contains("有限数值")), Is.True,
                Describe(badProblems));

            var badTo = new ActGuideLightNode { id = "guide-bad-to", start = 0f, length = 0.5f, toIntensity = float.PositiveInfinity };
            var badToProblems = ActValidator.Validate(_assetWith(badTo), Target);
            Assert.That(badToProblems.Any(p => p.IsError && p.NodeId == "guide-bad-to" && p.Message.Contains("有限数值")), Is.True,
                Describe(badToProblems));

            // Missing target component: validation Error even without playing.
            var plain = NewGameObject("Act11_GuideTargetWithoutLight");
            var noComponent = ActValidator.Validate(_assetWith(new ActGuideLightNode { id = "guide-missing" }), plain);
            Assert.That(noComponent.Any(p => p.IsError && p.NodeId == "guide-missing" && p.Message.Contains("Light")), Is.True,
                Describe(noComponent));
        }

        private ActAsset _assetWith(ActNode node)
        {
            var asset = ActAsset.CreateNew();
            asset.tracks.Clear();
            AddGuideTrack(asset, node);
            _tempAssets.Add(asset);
            return asset;
        }

        [Test]
        public void GuideExample_MissingTargetComponent_DisablesOnlyThatNode_WithLocatedNodeError()
        {
            AddGuideTrack(_asset, new ActGuideLightNode { id = "guide-missing-play", start = 0f, length = 0.5f });
            var plain = NewGameObject("Act11_GuideRunnerWithoutLight");
            var runner = plain.AddComponent<ActRunner>();
            runner.AutoUpdate = false;
            var started = 0;
            var completed = 0;
            var failed = 0;
            runner.Started += _ => started++;
            runner.Completed += _ => completed++;
            runner.Failed += _ => failed++;
            try
            {
                Assert.That(runner.Play(_asset), Is.True, Describe(runner.Problems));
                Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing), "只禁用坏节点；空时间线仍按 Duration 播完。");
                Assert.That(runner.LastError, Is.Null, "节点局部 Error 不设置 LastError。");
                Assert.That(started, Is.EqualTo(1));
                Assert.That(failed, Is.Zero);
                Assert.That(runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                    p.NodeId == "guide-missing-play" && p.Message.Contains("Light")), Is.True,
                    Describe(runner.Problems));
                Assert.That(plain.GetComponent<Light>(), Is.Null, "Play never adds components on its own.");

                runner.Tick(0.5f);
                Assert.That(runner.State, Is.EqualTo(ActRunnerState.Idle));
                Assert.That(completed, Is.EqualTo(1));
                Assert.That(failed, Is.Zero);
                Assert.That(plain.GetComponent<Light>(), Is.Null, "The disabled node never ran or added components.");
            }
            finally
            {
                runner.Dispose();
                UnityEngine.Object.DestroyImmediate(plain);
            }
        }

        // ---------------------------------------------------------------- 3. 运行生命周期

        [Test]
        public void GuideExample_RestoreInterpolatesAndRestoresOriginalValue()
        {
            _light.intensity = 2f;
            AddGuideTrack(_asset, new ActGuideLightNode
            {
                id = "guide-restore",
                start = 0f,
                length = 0.5f,
                fromIntensity = 1f,
                toIntensity = 3f,
                keepOnExit = false
            });

            Assert.That(Runner.Play(_asset), Is.True, Describe(Runner.Problems));
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Runner.Tick(0.25f);
            Assert.That(_light.intensity, Is.EqualTo(2f).Within(1e-4f), "u=0.5: 1 + (3-1)*0.5 = 2.");
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.25f).Within(1e-4f));

            Runner.Tick(0.25f); // reaches end (0.5): exit restores the pre-entry value, natural completion.
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(Runner.CurrentTime, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(_light.intensity, Is.EqualTo(2f).Within(1e-4f), "Restore puts back the value captured on first entry (2), not toIntensity.");
        }

        [Test]
        public void GuideExample_KeepHoldsValueAndLoopDoesNotAccumulateAcrossRounds()
        {
            _light.intensity = 2f;
            AddGuideTrack(_asset, new ActGuideLightNode
            {
                id = "guide-keep",
                start = 0f,
                length = 0.5f,
                fromIntensity = 2f,
                toIntensity = 5f,
                keepOnExit = true
            });

            Runner.Loop = true;
            Assert.That(Runner.Play(_asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.25f);
            Assert.That(_light.intensity, Is.EqualTo(3.5f).Within(1e-4f), "Keep node active: 2 + (5-2)*0.5 = 3.5.");
            Runner.Tick(0.25f); // round end -> keep writes 5, then rewind -> OnRoundReset restores the session baseline 2.
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
            Assert.That(_light.intensity, Is.EqualTo(2f).Within(1e-4f),
                "Round reset restores the baseline so Keep never accumulates across loop rounds.");

            Runner.Tick(0.25f); // round 2: 2 + (5-2)*0.5 = 3.5 again (same as round 1).
            Assert.That(_light.intensity, Is.EqualTo(3.5f).Within(1e-4f));

            // Stop mid-round with Keep: the active node's current value stays (u=0.5 -> 3.5).
            Runner.Stop();
            Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Idle));
            Assert.That(_light.intensity, Is.EqualTo(3.5f).Within(1e-4f), "Stop exits silently; Keep leaves the current value in place.");
        }

        [Test]
        public void GuideExample_SeekRebuildMatchesForwardAdvance()
        {
            _light.intensity = 2f;
            AddGuideTrack(_asset, new ActGuideLightNode
            {
                id = "guide-seek",
                start = 0.1f,
                length = 0.5f,
                fromIntensity = 1f,
                toIntensity = 4f
            });

            Assert.That(Runner.Play(_asset), Is.True, Describe(Runner.Problems));
            Runner.Tick(0.35f); // forward: local 0.25 → u=0.5 → 2.5
            var forward = _light.intensity;
            Runner.Seek(0.35f); // rebuild: exit (restore baseline 2) → re-enter → tick at 0.25 → same 2.5
            Assert.That(_light.intensity, Is.EqualTo(forward).Within(1e-4f));
            Assert.That(_light.intensity, Is.EqualTo(2.5f).Within(1e-4f));
            Runner.Seek(0.05f); // before the interval → baseline restored
            Assert.That(_light.intensity, Is.EqualTo(2f).Within(1e-4f));
            Runner.Stop();
        }

        // ---------------------------------------------------------------- 4. 自动属性面板

        [Test]
        public void GuideExample_AutoInspector_RendersAllPublicFields_WithoutAnyCustomDrawer()
        {
            AddGuideTrack(_asset, new ActGuideLightNode { id = "guide-panel" });

            // No custom inspector was registered or attributed: the registry falls back to the generic auto fields.
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActGuideLightNode)), Is.Null,
                "The guide example must not need a custom drawer to get a panel.");
            Assert.That(ActNodeInspectorRegistry.TryResolve(typeof(ActGuideLightNode), out var inspector, out var error), Is.True);
            Assert.That(inspector, Is.Null);
            Assert.That(error, Is.Null);

            using var serialized = new SerializedObject(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(nodeProperty, Is.Not.Null);
            var fieldNames = ActNodeProperties.Fields(nodeProperty).Select(p => p.name).ToArray();
            Assert.That(fieldNames, Is.EquivalentTo(new[] { "fromIntensity", "toIntensity", "keepOnExit" }),
                "Auto fields are the node's public serialized fields except the shared id/start/length controls.");

            // Mirror ActEditorWindow.AddAutoFields: one bound PropertyField per auto field.
            var container = new VisualElement { name = "ActInspectorFields" };
            foreach (var property in ActNodeProperties.Fields(nodeProperty))
            {
                var field = new PropertyField(property.Copy(), property.displayName)
                {
                    name = "ActField_" + property.name
                };
                BindingExtensions.BindProperty(field, property);
                container.Add(field);
            }

            foreach (var name in new[] { "fromIntensity", "toIntensity", "keepOnExit" })
            {
                Assert.That(container.Q<PropertyField>("ActField_" + name), Is.Not.Null, "Auto panel must render " + name);
            }

            Assert.That(container.Q<PropertyField>("ActField_id"), Is.Null);
            Assert.That(container.Q<PropertyField>("ActField_start"), Is.Null);
            Assert.That(container.Q<PropertyField>("ActField_length"), Is.Null);

            // Field edits through SerializedProperty reach the node and can be undone (standard PropertyField path).
            Undo.IncrementCurrentGroup();
            nodeProperty.FindPropertyRelative("toIntensity").floatValue = 7f;
            nodeProperty.FindPropertyRelative("keepOnExit").boolValue = true;
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            Assert.That(EditorUtility.IsDirty(_asset), Is.True);
            var edited = (ActGuideLightNode)_asset.tracks[0].nodes[0];
            Assert.That(edited.toIntensity, Is.EqualTo(7f));
            Assert.That(edited.keepOnExit, Is.True);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(((ActGuideLightNode)_asset.tracks[0].nodes[0]).toIntensity, Is.EqualTo(2f), "Undo restores the auto-panel field edit.");
            Undo.ClearUndo(_asset);
        }
    }
}
