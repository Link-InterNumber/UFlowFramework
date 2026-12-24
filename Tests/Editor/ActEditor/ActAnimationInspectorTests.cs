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
    /// 07 动画片段节点属性面板接缝（EditMode）：
    ///  - 内置绘制器自动登记；clip 选择器（ObjectField）+ 可手填路径（TextField）+ loop/speedMultiplier（PropertyField）；
    ///  - 只读显示自然时长 D=clip.length、节点时长 L 与当前有效倍率；换片段/调速度/拉边/刷新比例都不会自动改写 length；
    ///  - 只有显式点击「将 length 设为自然时长」才把 length 写为 clip.length（遵守 ≥0.01、同轨道不重叠、Undo/Redo）；
    ///  - 全部写入经 SerializedProperty → Undo/Redo；公共区时间编辑后经 IActNodeInspectorRefresh 刷新倍率显示。
    /// </summary>
    public class ActAnimationInspectorTests : ActAnimationTestBase
    {
        private string _clipPath;
        private AnimationClip _clipAsset;

        [SetUp]
        public void InspectorClipSetUp()
        {
            _clipPath = TempFolder + "/Act07_InspectorClip.anim";
            var clip = AnimationTestClips.LinearPositionX(2.5f, 10f, "Act07_InspectorClip");
            AssetDatabase.CreateAsset(clip, _clipPath);
            AssetDatabase.ImportAsset(_clipPath, ImportAssetOptions.ForceUpdate);
            _clipAsset = AssetDatabase.LoadAssetAtPath<AnimationClip>(_clipPath);
            Assert.That(_clipAsset, Is.Not.Null, "Temporary clip asset must load for the inspector tests.");
            Assert.That(_clipAsset.length, Is.EqualTo(2.5f).Within(1e-4f));
        }

        [TearDown]
        public void InspectorClipTearDown()
        {
            AssetDatabase.DeleteAsset(_clipPath);
            _clipAsset = null;
        }

        private ActAnimationNode AddNode(ActAnimationNode node)
        {
            if (Asset.tracks.Count == 0)
            {
                Asset.tracks.Add(ActTrack.CreateDefault(1));
            }

            Asset.tracks[0].nodes.Add(node);
            return node;
        }

        private static SerializedObject CreateSerialized(ActAsset asset)
        {
            var serialized = new SerializedObject(asset);
            serialized.Update();
            return serialized;
        }

        private static ActAnimationInspectorEditor CreateEditor(ActAsset asset, out SerializedObject serialized)
        {
            serialized = CreateSerialized(asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(nodeProperty, Is.Not.Null);
            var node = (ActAnimationNode)asset.tracks[0].nodes[0];
            var context = new ActNodeInspectorContext(serialized, nodeProperty, node, ActNodeRegistry.Find(typeof(ActAnimationNode)));
            var inspector = ActNodeInspectorRegistry.Resolve(typeof(ActAnimationNode));
            Assert.That(inspector, Is.Not.Null, "Animation node must have a built-in custom inspector.");
            Assert.That(inspector, Is.TypeOf<ActAnimationInspector>());
            var editor = ((ActAnimationInspector)inspector).CreateEditor(context);
            Assert.That(editor, Is.Not.Null);
            Assert.That(editor.Root.name, Is.EqualTo("ActAnimationInspector"));
            return editor;
        }

        // ---------------------------------------------------------------- 注册与控件

        [Test]
        public void Inspector_IsAutomaticallyRegistered_AndExposesClipPickerPathLoopSpeedAndDerivedReadouts()
        {
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActAnimationNode)), Is.TypeOf<ActAnimationInspector>());
            Assert.That(ActNodeInspectorRegistry.Unregister(typeof(ActAnimationNode)), Is.False,
                "The built-in animation inspector is not an explicit registration and cannot be removed by Unregister.");
            Assert.That(ActNodeInspectorRegistry.TryResolve(typeof(ActAnimationNode), out var resolved, out var error), Is.True);
            Assert.That(resolved, Is.TypeOf<ActAnimationInspector>());
            Assert.That(error, Is.Null);

            // Explicit registration still overrides the built-in fallback (same contract as the numeric inspector).
            ActNodeInspectorRegistry.Register(typeof(ActAnimationNode), context => new Label("override"));
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActAnimationNode)), Is.Not.TypeOf<ActAnimationInspector>());
            ActNodeInspectorRegistry.Unregister(typeof(ActAnimationNode));
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActAnimationNode)), Is.TypeOf<ActAnimationInspector>());

            AddNode(Animation("anim", string.Empty, 0f, 1f));
            var editor = CreateEditor(Asset, out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var picker = root.Q<ObjectField>("ActAnimationClipPicker");
                Assert.That(picker, Is.Not.Null);
                Assert.That(picker.objectType, Is.EqualTo(typeof(AnimationClip)));
                Assert.That(picker.allowSceneObjects, Is.False);
                var pathField = root.Q<TextField>("ActAnimationClipPathField");
                Assert.That(pathField, Is.Not.Null);
                Assert.That(pathField.isDelayed, Is.True, "Manual path entry commits on Enter/focus loss.");
                Assert.That(root.Q<Button>("ActAnimationClearClipButton"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActAnimationClipInfo"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActAnimationLoopField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActAnimationSpeedField"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActAnimationRateInfo"), Is.Not.Null);
                Assert.That(root.Q<Button>("ActAnimationApplyNaturalLengthButton"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActAnimationInspectorError"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActAnimationHint"), Is.Not.Null);
                Assert.That(root is IActNodeInspectorRefresh, Is.True,
                    "The custom inspector root implements IActNodeInspectorRefresh so the window can refresh derived info.");

                // Empty path: explicit blocking hint, no natural duration, apply-natural-length disabled.
                Assert.That(root.Q<Label>("ActAnimationClipInfo").text, Does.Contain("未指定动画片段").And.Contain("校验 Error"));
                Assert.That(root.Q<Label>("ActAnimationClipInfo").text, Does.Contain("自然时长"));
                Assert.That(root.Q<Label>("ActAnimationRateInfo").text, Does.Contain("节点时长 L = 1").And.Contain("选定片段后"));
                Assert.That(root.Q<Button>("ActAnimationApplyNaturalLengthButton").enabledSelf, Is.False);
                Assert.That(picker.value, Is.Null);
                Assert.That(pathField.value, Is.Empty);

                // The node's public fields are all reachable through SerializedProperty (PropertyFields bind to these).
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                Assert.That(nodeProperty.FindPropertyRelative("clip"), Is.Not.Null);
                Assert.That(nodeProperty.FindPropertyRelative("clip").FindPropertyRelative("assetPath"), Is.Not.Null);
                Assert.That(nodeProperty.FindPropertyRelative("loop").propertyType, Is.EqualTo(SerializedPropertyType.Boolean));
                Assert.That(nodeProperty.FindPropertyRelative("speedMultiplier").propertyType, Is.EqualTo(SerializedPropertyType.Float));
            }
        }

        // ---------------------------------------------------------------- clip 选择器 / 手填 / 只读派生

        [Test]
        public void ClipPicker_WritesAssetPath_ShowsNaturalDurationAndRate_AndNeverRewritesLength()
        {
            var node = AddNode(Animation("anim", string.Empty, 0f, 3f));
            node.speedMultiplier = 1f;
            var editor = CreateEditor(Asset, out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var picker = root.Q<ObjectField>("ActAnimationClipPicker");
                var pathField = root.Q<TextField>("ActAnimationClipPathField");
                var clipInfo = root.Q<Label>("ActAnimationClipInfo");
                var rateInfo = root.Q<Label>("ActAnimationRateInfo");
                var apply = root.Q<Button>("ActAnimationApplyNaturalLengthButton");

                // The ObjectField's value-changed callback is a one-line delegation to SelectClip (which the picker UI and tests
                // share): it writes clip.assetPath via SerializedProperty. (Detached UI Toolkit fields do not dispatch ChangeEvents.)
                Assert.That(editor.SelectClip(_clipAsset), Is.True);

                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath), "The picker writes the asset path into AssetPath<AnimationClip>.");
                Assert.That(EditorUtility.IsDirty(Asset), Is.True, "Field edits mark the Act dirty.");
                Assert.That(pathField.value, Is.EqualTo(_clipPath), "Manual text field mirrors the selected path.");
                Assert.That(picker.value, Is.SameAs(_clipAsset));
                Assert.That(clipInfo.text, Does.Contain("自然时长 D = clip.length = 2.5 s").And.Contain("Act07_InspectorClip"));
                Assert.That(clipInfo.style.color.value, Is.EqualTo(new Color(0.55f, 0.85f, 0.62f, 1f)));
                // L=3, D=2.5, speed=1 -> rate = 1 * 2.5 / 3 = 0.833333...
                Assert.That(editor.EffectiveRate, Is.EqualTo(2.5f / 3f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 3").And.Contain("speedMultiplier = 1")
                    .And.Contain("自然时长 D = 2.5").And.Contain("有效倍率 = 0.833"));
                Assert.That(rateInfo.text, Does.Contain("非循环"));
                Assert.That(apply.enabledSelf, Is.True);
                Assert.That(node.length, Is.EqualTo(3f), "Selecting a clip must NOT auto-rewrite the user's length.");
                Assert.That(node.speedMultiplier, Is.EqualTo(1f), "Selecting a clip does not touch speedMultiplier.");
                Assert.That(node.loop, Is.False, "Selecting a clip does not touch loop.");

                // Undo/Redo of the picker write (SerializedProperty + Undo).
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(node.clip.assetPath, Is.Empty, "Undo restores the empty path.");
                Undo.PerformRedo();
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath), "Redo restores the picked path.");
                Assert.That(node.length, Is.EqualTo(3f), "Undo/Redo never changes length.");
                editor.RefreshDerived();
                Assert.That(editor.EffectiveRate, Is.EqualTo(2.5f / 3f).Within(1e-5f));

                // Manual path entry (what the TextField's value-changed callback delegates to: SetClipPath) with a missing asset.
                Assert.That(editor.SetClipPath("Assets/Does/Not/Exist_Act07.anim"), Is.True);
                Assert.That(node.clip.assetPath, Is.EqualTo("Assets/Does/Not/Exist_Act07.anim"));
                Assert.That(clipInfo.text, Does.Contain("找不到 AnimationClip 资产").And.Contain("Assets/Does/Not/Exist_Act07.anim")
                    .And.Contain("加载会失败"), "A non-existent path is surfaced clearly, not silently.");
                Assert.That(clipInfo.style.color.value, Is.EqualTo(new Color(1f, 0.76f, 0.36f, 1f)), "Missing asset is a warning (runtime load failure).");
                Assert.That(editor.EffectiveRate, Is.Zero);
                Assert.That(rateInfo.text, Does.Contain("片段资产未知"));
                Assert.That(apply.enabledSelf, Is.False, "Cannot apply a natural duration without a resolvable clip.");
                Assert.That(picker.value, Is.Null);
                Assert.That(node.length, Is.EqualTo(3f), "Typing a path never rewrites length.");

                // Typed path with surrounding whitespace is trimmed.
                Assert.That(editor.SetClipPath("  " + _clipPath + "  "), Is.True);
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath), "Asset paths are stored trimmed.");
                Assert.That(clipInfo.text, Does.Contain("自然时长 D = clip.length = 2.5 s"));
                Assert.That(picker.value, Is.SameAs(_clipAsset), "A valid manual path resolves back into the picker.");

                // "清除" button clears only the path.
                ActAnimationUiTest.Click(root.Q<Button>("ActAnimationClearClipButton"));
                Assert.That(node.clip.assetPath, Is.Empty);
                Assert.That(node.length, Is.EqualTo(3f), "Clearing the clip never rewrites length.");
                Assert.That(clipInfo.text, Does.Contain("未指定动画片段"));
                Assert.That(apply.enabledSelf, Is.False);
                Assert.That(picker.value, Is.Null);
                Assert.That(editor.EffectiveRate, Is.Zero);

                // Direct SelectClip(null) behaves like clear; SelectClip(clip) writes again.
                Assert.That(editor.SelectClip(null), Is.False, "Already empty: no write.");
                Assert.That(editor.SelectClip(_clipAsset), Is.True);
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath));
                Assert.That(node.length, Is.EqualTo(3f));
            }
        }

        [Test]
        public void SpeedAndLoop_UpdatesDeriveRateDisplay_AndNeverRewriteLength()
        {
            var node = AddNode(Animation("anim", _clipPath, 0f, 4f));
            node.speedMultiplier = 1f;
            node.loop = false;
            var editor = CreateEditor(Asset, out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var rateInfo = root.Q<Label>("ActAnimationRateInfo");
                // L=4, D=2.5, speed=1 -> 0.625
                Assert.That(editor.EffectiveRate, Is.EqualTo(0.625f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("有效倍率 = 0.625").And.Contain("自然时长 D = 2.5").And.Contain("节点时长 L = 4"));
                Assert.That(node.length, Is.EqualTo(4f));

                // User edits the speedMultiplier serialized field (what the bound PropertyField writes), then the window
                // asks the custom inspector to refresh derived readouts (IActNodeInspectorRefresh).
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                Undo.IncrementCurrentGroup();
                nodeProperty.FindPropertyRelative("speedMultiplier").floatValue = 2f;
                nodeProperty.FindPropertyRelative("loop").boolValue = true;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();

                Assert.That(node.speedMultiplier, Is.EqualTo(2f));
                Assert.That(node.loop, Is.True);
                Assert.That(node.length, Is.EqualTo(4f), "Changing speedMultiplier/loop must NOT rewrite length.");
                // L=4, D=2.5, speed=2 -> 2 * 2.5 / 4 = 1.25
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.25f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("speedMultiplier = 2").And.Contain("有效倍率 = 1.25").And.Contain("循环（对 D 取模）"));
                Assert.That(rateInfo.style.color.value, Is.EqualTo(new Color(0.55f, 0.85f, 0.62f, 1f)));

                // Undo both fields in one group, refresh -> rate back to 0.625 and length still 4.
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                editor.RefreshDerived();
                Assert.That(node.speedMultiplier, Is.EqualTo(1f));
                Assert.That(node.loop, Is.False);
                Assert.That(node.length, Is.EqualTo(4f), "Undo of speed/loop never rewrites length.");
                Assert.That(editor.EffectiveRate, Is.EqualTo(0.625f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("有效倍率 = 0.625").And.Contain("非循环"));
            }
        }

        [Test]
        public void LengthEditedInCommonInspectorField_RefreshDerivedUpdatesRate_AndLengthIsNotRewritten()
        {
            var node = AddNode(Animation("anim", _clipPath, 0f, 2f));
            var editor = CreateEditor(Asset, out var serialized);
            using (serialized)
            {
                var rateInfo = editor.Root.Q<Label>("ActAnimationRateInfo");
                // L=2, D=2.5 -> 1.25
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.25f).Within(1e-5f));

                // What the window's public start/length fields do on commit: ActNodeProperties.EditTime (SerializedProperty + Undo).
                var error = ActNodeProperties.EditTime(serialized, 0, 0, 0f, 5f);
                Assert.That(error, Is.Null);
                Assert.That(node.length, Is.EqualTo(5f));
                // The window calls RefreshDerived() after a common time-field edit (IActNodeInspectorRefresh).
                ((IActNodeInspectorRefresh)editor.Root).RefreshDerived();
                // L=5, D=2.5 -> 0.5
                Assert.That(editor.EffectiveRate, Is.EqualTo(0.5f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 5").And.Contain("有效倍率 = 0.5"));
                Assert.That(node.length, Is.EqualTo(5f), "Refreshing derived info must not rewrite length.");
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath), "Refreshing derived info must not touch the clip path.");

                // Undo the time edit (like Ctrl+Z): length back to 2, refresh -> 1.25 again; nothing auto-applied.
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                ((IActNodeInspectorRefresh)editor.Root).RefreshDerived();
                Assert.That(node.length, Is.EqualTo(2f));
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.25f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 2").And.Contain("有效倍率 = 1.25"));
            }
        }

        // ---------------------------------------------------------------- 显式应用自然时长

        [Test]
        public void ApplyNaturalLength_IsExplicitButtonAction_Undoable_AndOnlyWritesLength()
        {
            var node = AddNode(Animation("anim", _clipPath, 0.25f, 4f));
            node.speedMultiplier = 1.5f;
            node.loop = true;
            var editor = CreateEditor(Asset, out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var apply = root.Q<Button>("ActAnimationApplyNaturalLengthButton");
                var rateInfo = root.Q<Label>("ActAnimationRateInfo");
                Assert.That(apply.enabledSelf, Is.True);
                Assert.That(node.length, Is.EqualTo(4f), "Merely opening the inspector/loading the clip never rewrites length.");

                // Before the explicit click: no rewrite after refresh/derived update.
                editor.RefreshDerived();
                Assert.That(node.length, Is.EqualTo(4f));

                ActAnimationUiTest.Click(apply);

                Assert.That(node.length, Is.EqualTo(2.5f).Within(1e-5f), "Clicking the button sets length = clip.length (2.5).");
                Assert.That(node.start, Is.EqualTo(0.25f), "Only length changes; start is preserved.");
                Assert.That(node.speedMultiplier, Is.EqualTo(1.5f), "speedMultiplier is preserved.");
                Assert.That(node.loop, Is.True, "loop is preserved.");
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath), "clip path is preserved.");
                Assert.That(EditorUtility.IsDirty(Asset), Is.True);
                // L=2.5, D=2.5, speed=1.5 -> 1.5
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.5f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 2.5").And.Contain("有效倍率 = 1.5"));
                // Refresh after applying must be stable (not repeatedly rewriting anything).
                editor.RefreshDerived();
                Assert.That(node.length, Is.EqualTo(2.5f));
                Assert.That(node.speedMultiplier, Is.EqualTo(1.5f));

                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(node.length, Is.EqualTo(4f), "Undo restores the previous length.");
                editor.RefreshDerived();
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.5f * 2.5f / 4f).Within(1e-5f));
                Undo.PerformRedo();
                Assert.That(node.length, Is.EqualTo(2.5f), "Redo re-applies the explicit length change.");
                editor.RefreshDerived();
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.5f).Within(1e-5f));
            }
        }

        [Test]
        public void ApplyNaturalLength_RespectsSameTrackOverlap_ReportsReason_DoesNotWriteOrRecordUndo()
        {
            var node = AddNode(Animation("first", _clipPath, 0f, 1f));
            var blocker = new KernelProbeNode { id = "blocker", start = 2f, length = 2f, log = false };
            Asset.tracks[0].nodes.Add(blocker);
            var editor = CreateEditor(Asset, out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var errorLabel = root.Q<Label>("ActAnimationInspectorError");
                var beforeProblems = ActValidator.Validate(Asset, Target);
                Assert.That(beforeProblems.Any(p => p.IsError), Is.False, Describe(beforeProblems));
                Assert.That(node.length, Is.EqualTo(1f));

                // Setting length to D=2.5 would overlap the blocker [2,4) on the same track -> rejected.
                ActAnimationUiTest.Click(root.Q<Button>("ActAnimationApplyNaturalLengthButton"));

                Assert.That(node.length, Is.EqualTo(1f), "An overlapping natural length must not be written.");
                Assert.That(errorLabel.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(errorLabel.text, Does.Contain("未修改 length").And.Contain("重叠"));
                Assert.That(ActValidator.Validate(Asset, Target).Any(p => p.IsError), Is.False, "Still valid after the rejected apply.");
                Assert.That(editor.EffectiveRate, Is.EqualTo(2.5f / 1f).Within(1e-5f), "Rate display still reflects the unchanged L=1.");

                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo(); // must be a no-op for this rejected action (no new undo record)
                Assert.That(node.length, Is.EqualTo(1f), "A rejected apply leaves no undo record that changes length.");
            }
        }

        [Test]
        public void ApplyNaturalLength_ZeroLengthClip_IsRejectedWithReason()
        {
            var zeroPath = TempFolder + "/ZeroClip.anim";
            var zeroClip = new AnimationClip { name = "Act07_ZeroClip" };
            zeroClip.SetCurve(string.Empty, typeof(Transform), "test.x", new AnimationCurve(new Keyframe(0f, 1f)));
            AssetDatabase.CreateAsset(zeroClip, zeroPath);
            AssetDatabase.ImportAsset(zeroPath, ImportAssetOptions.ForceUpdate);
            try
            {
                var loaded = AssetDatabase.LoadAssetAtPath<AnimationClip>(zeroPath);
                Assert.That(loaded, Is.Not.Null);
                Assert.That(loaded.length, Is.EqualTo(0f).Within(1e-6f));

                var node = AddNode(Animation("anim", zeroPath, 0f, 2f));
                var editor = CreateEditor(Asset, out var serialized);
                using (serialized)
                {
                    var root = editor.Root;
                    Assert.That(root.Q<Label>("ActAnimationClipInfo").text, Does.Contain("自然时长 D = clip.length = 0 s"));
                    Assert.That(root.Q<Label>("ActAnimationRateInfo").text, Does.Contain("有效倍率 0").And.Contain("Warning"));
                    Assert.That(root.Q<Button>("ActAnimationApplyNaturalLengthButton").enabledSelf, Is.False,
                        "A zero-length clip cannot be applied as a node length (length must be ≥ 0.01).");
                    var error = editor.ApplyNaturalLength();
                    Assert.That(error, Is.Not.Null.And.Contain("自然时长无效"));
                    Assert.That(node.length, Is.EqualTo(2f), "Length stays unchanged for a zero-length clip.");
                    Assert.That(root.Q<Label>("ActAnimationInspectorError").text, Does.Contain("自然时长无效"));
                }
            }
            finally
            {
                AssetDatabase.DeleteAsset(zeroPath);
            }
        }

        [Test]
        public void InvalidSpeedMultiplier_IsSurfacedByInspector_AndEndToEndBlocksPlay()
        {
            var node = AddNode(Animation("anim", _clipPath, 0f, 2f, speed: 0f));
            var editor = CreateEditor(Asset, out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var rateInfo = root.Q<Label>("ActAnimationRateInfo");
                Assert.That(rateInfo.text, Does.Contain("speedMultiplier 必须为正的有限数值").And.Contain("校验 Error"));
                Assert.That(rateInfo.style.color.value, Is.EqualTo(new Color(1f, 0.46f, 0.42f, 1f)));
                Assert.That(editor.EffectiveRate, Is.Zero);

                var problems = ActValidator.Validate(Asset, Target);
                Assert.That(problems.Any(p => p.IsError && p.NodeId == "anim" && p.Message.Contains("speedMultiplier")), Is.True, Describe(problems));

                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing), "非法 speedMultiplier 只禁用该节点，不阻塞整条。");
                Assert.That(Runner.LastError, Is.Null);
                Assert.That(Runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                    p.NodeId == "anim" && p.Message.Contains("speedMultiplier")), Is.True,
                    Describe(Runner.Problems));
                Assert.That(Loader.GetAllLoadedAssets(), Is.Empty, "No clip load starts for an invalid node.");
                Assert.That(ActAnimationNode.DiagnosticLoads, Is.Zero);
                Runner.Stop();

                // Fix through the serialized path -> display recovers and the same asset plays.
                node.speedMultiplier = 1f;
                editor.RefreshDerived();
                Assert.That(rateInfo.text, Does.Contain("有效倍率 = 1.25"));
                Assert.That(ActValidator.Validate(Asset, Target).Any(p => p.IsError), Is.False, Describe(ActValidator.Validate(Asset, Target)));
                Assert.That(Runner.Play(Asset), Is.True, Describe(Runner.Problems));
                Assert.That(Runner.State, Is.EqualTo(ActRunnerState.Playing));
                Assert.That(ActAnimationNode.DiagnosticLoads, Is.EqualTo(1), "The fixed node loads the real clip asset.");
                Assert.That(Loader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { _clipPath }));
            }
        }

        [Test]
        public void Inspector_RepeatedClipSwitchesAndRefreshes_NeverRewriteUserLength()
        {
            var otherPath = TempFolder + "/InspectorClip2.anim";
            var other = AnimationTestClips.LinearPositionX(1.25f, 10f, "Act07_InspectorClip2");
            AssetDatabase.CreateAsset(other, otherPath);
            AssetDatabase.ImportAsset(otherPath, ImportAssetOptions.ForceUpdate);
            try
            {
                var loadedOther = AssetDatabase.LoadAssetAtPath<AnimationClip>(otherPath);
                var node = AddNode(Animation("anim", _clipPath, 0f, 7f));
                var editor = CreateEditor(Asset, out var serialized);
                using (serialized)
                {
                    var picker = editor.Root.Q<ObjectField>("ActAnimationClipPicker");
                    for (var i = 0; i < 3; i++)
                    {
                        editor.SelectClip(loadedOther);
                        editor.RefreshDerived();
                        editor.SelectClip(_clipAsset);
                        editor.RefreshDerived();
                        editor.SetClipPath(string.Empty);
                        editor.SetClipPath(_clipPath);
                    }

                    Assert.That(node.length, Is.EqualTo(7f),
                        "Switching clips, clearing paths, refreshing and re-resolving never override the author's length.");
                    Assert.That(picker.value, Is.SameAs(_clipAsset), "The picker mirrors the resolved clip after the switches.");
                    Assert.That(editor.EffectiveRate, Is.EqualTo(2.5f / 7f).Within(1e-5f));
                    Assert.That(editor.Root.Q<Label>("ActAnimationRateInfo").text, Does.Contain("节点时长 L = 7"));

                    // Explicit button is the only thing that changes length to D.
                    ActAnimationUiTest.Click(editor.Root.Q<Button>("ActAnimationApplyNaturalLengthButton"));
                    Assert.That(node.length, Is.EqualTo(2.5f).Within(1e-5f));
                }
            }
            finally
            {
                AssetDatabase.DeleteAsset(otherPath);
            }
        }
    }
}
