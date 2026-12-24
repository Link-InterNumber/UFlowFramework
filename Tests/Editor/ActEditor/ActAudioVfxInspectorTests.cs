using System;
using System.Collections.Generic;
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
    /// 08 音效 / 特效 Prefab 节点属性面板与 UI 标记接缝（EditMode）：
    ///  - 两个内置绘制器自动登记（可被显式 Register 覆盖）；AudioClip / Prefab ObjectField + 手填路径 + 清除 + 全部绑定字段；
    ///  - 音效：只读显示自然时长（仅显示、不拉伸）与生效音量（越界钳制 + Warning/NaN Error）；不改写 length；Undo/Redo；
    ///  - 特效：只读显示自然时长 D 与有效 simulationSpeed = speedMultiplier × D / length；公共区 length 编辑后经
    ///    IActNodeInspectorRefresh 立即重算；无粒子系统 Prefab 给出 Warning 提示；Undo/Redo；
    ///  - PlayModeOnly 标记可被 UI 识别：描述符标记文案「需 Play 模式预览」、真实属性面板徽标构建、时间轴悬停 tooltip 构建。
    /// </summary>
    public class ActAudioVfxInspectorTests : ActAudioVfxTestBase
    {
        private readonly List<string> _createdPrefabs = new List<string>();
        private string _clipPath;
        private AudioClip _clip;

        [SetUp]
        public void InspectorSetUp()
        {
            _clip = FindExistingAudioClip();
            Assert.That(_clip, Is.Not.Null, "属性面板测试需要一个既存 AudioClip 资产（只读，不修改）。");
            _clipPath = AssetDatabase.GetAssetPath(_clip);
        }

        [TearDown]
        public void InspectorTearDown()
        {
            for (var i = 0; i < _createdPrefabs.Count; i++)
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(_createdPrefabs[i]) != null)
                {
                    AssetDatabase.DeleteAsset(_createdPrefabs[i]);
                }
            }

            _createdPrefabs.Clear();
            _clip = null;
            _clipPath = null;
        }

        private string CreatePrefabAsset(params ParticleSpec[] specs)
        {
            var source = NewVfxPrefab("Act08_InspectorVfx", specs);
            var fileName = "Act08_Ins_" + Guid.NewGuid().ToString("N") + ".prefab";
            var prefab = SavePrefabAsset(source, fileName);
            var path = AssetDatabase.GetAssetPath(prefab);
            _createdPrefabs.Add(path);
            return path;
        }

        private static SerializedObject CreateSerialized(ActAsset asset)
        {
            var serialized = new SerializedObject(asset);
            serialized.Update();
            return serialized;
        }

        private ActAudioInspectorEditor CreateAudioEditor(out SerializedObject serialized)
        {
            serialized = CreateSerialized(Asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(nodeProperty, Is.Not.Null);
            var node = (ActAudioNode)Asset.tracks[0].nodes[0];
            var context = new ActNodeInspectorContext(serialized, nodeProperty, node, ActNodeRegistry.Find(typeof(ActAudioNode)));
            var inspector = ActNodeInspectorRegistry.Resolve(typeof(ActAudioNode));
            Assert.That(inspector, Is.Not.Null, "音效节点必须有内置自定义属性面板。");
            Assert.That(inspector, Is.TypeOf<ActAudioInspector>());
            var editor = ((ActAudioInspector)inspector).CreateEditor(context);
            Assert.That(editor, Is.Not.Null);
            Assert.That(editor.Root.name, Is.EqualTo("ActAudioInspector"));
            return editor;
        }

        private ActVfxInspectorEditor CreateVfxEditor(out SerializedObject serialized)
        {
            serialized = CreateSerialized(Asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(nodeProperty, Is.Not.Null);
            var node = (ActVfxPrefabNode)Asset.tracks[0].nodes[0];
            var context = new ActNodeInspectorContext(serialized, nodeProperty, node, ActNodeRegistry.Find(typeof(ActVfxPrefabNode)));
            var inspector = ActNodeInspectorRegistry.Resolve(typeof(ActVfxPrefabNode));
            Assert.That(inspector, Is.Not.Null, "特效 Prefab 节点必须有内置自定义属性面板。");
            Assert.That(inspector, Is.TypeOf<ActVfxInspector>());
            var editor = ((ActVfxInspector)inspector).CreateEditor(context);
            Assert.That(editor, Is.Not.Null);
            Assert.That(editor.Root.name, Is.EqualTo("ActVfxInspector"));
            return editor;
        }

        // ---------------------------------------------------------------- 注册 / 控件

        [Test]
        public void Inspectors_AreAutomaticallyRegistered_AndExposeAllFieldsAndReadouts()
        {
            foreach (var type in new[] { typeof(ActAudioNode), typeof(ActVfxPrefabNode) })
            {
                Assert.That(ActNodeInspectorRegistry.Resolve(type), Is.Not.Null, type.Name + " 应有内置绘制器。");
                Assert.That(ActNodeInspectorRegistry.Unregister(type), Is.False, "内置绘制器不是显式登记，Unregister 不能移除。");
                Assert.That(ActNodeInspectorRegistry.TryResolve(type, out var resolved, out var error), Is.True);
                Assert.That(resolved, Is.Not.Null);
                Assert.That(error, Is.Null);
            }

            // 显式 Register 仍可覆盖内置绘制器；Unregister 恢复内置。
            ActNodeInspectorRegistry.Register(typeof(ActAudioNode), ctx => new Label("override"));
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActAudioNode)), Is.Not.TypeOf<ActAudioInspector>());
            ActNodeInspectorRegistry.Unregister(typeof(ActAudioNode));
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActAudioNode)), Is.TypeOf<ActAudioInspector>());
            ActNodeInspectorRegistry.Register(typeof(ActVfxPrefabNode), ctx => new Label("override"));
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActVfxPrefabNode)), Is.Not.TypeOf<ActVfxInspector>());
            ActNodeInspectorRegistry.Unregister(typeof(ActVfxPrefabNode));
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActVfxPrefabNode)), Is.TypeOf<ActVfxInspector>());

            // --- 音效控件
            AddTrack(Audio("audio", string.Empty, 0f, 1f));
            var audioEditor = CreateAudioEditor(out var audioSerialized);
            using (audioSerialized)
            {
                var root = audioEditor.Root;
                var picker = root.Q<ObjectField>("ActAudioClipPicker");
                Assert.That(picker, Is.Not.Null);
                Assert.That(picker.objectType, Is.EqualTo(typeof(AudioClip)));
                Assert.That(picker.allowSceneObjects, Is.False);
                var pathField = root.Q<TextField>("ActAudioClipPathField");
                Assert.That(pathField, Is.Not.Null);
                Assert.That(pathField.isDelayed, Is.True);
                Assert.That(root.Q<Button>("ActAudioClearClipButton"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActAudioClipInfo"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActAudioVolumeField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActAudioLoopField"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActAudioRateInfo"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActAudioHint"), Is.Not.Null);
                Assert.That(root is IActNodeInspectorRefresh, Is.True);

                // 所有公开字段均可经 SerializedProperty 触达（PropertyField 绑定这些）。
                var nodeProperty = ActNodeProperties.Find(audioSerialized, 0, 0);
                Assert.That(nodeProperty.FindPropertyRelative("clip").FindPropertyRelative("assetPath"), Is.Not.Null);
                Assert.That(nodeProperty.FindPropertyRelative("volume").propertyType, Is.EqualTo(SerializedPropertyType.Float));
                Assert.That(nodeProperty.FindPropertyRelative("loop").propertyType, Is.EqualTo(SerializedPropertyType.Boolean));

                // 空路径：明确 Error 提示、无自然时长。
                Assert.That(root.Q<Label>("ActAudioClipInfo").text, Does.Contain("未指定音频片段").And.Contain("校验 Error"));
                Assert.That(root.Q<Label>("ActAudioRateInfo").text, Does.Contain("选定片段后显示自然时长").And.Contain("pitch 固定 1"));
                Assert.That(picker.value, Is.Null);
                Assert.That(pathField.value, Is.Empty);
            }

            // --- 特效控件
            Asset.tracks.Clear();
            var prefabPath = CreatePrefabAsset(new ParticleSpec(2f, 0.5f), new ParticleSpec(1f));
            AddTrack(Vfx("vfx", prefabPath, 0f, 2f));
            var vfxEditor = CreateVfxEditor(out var vfxSerialized);
            using (vfxSerialized)
            {
                var root = vfxEditor.Root;
                var picker = root.Q<ObjectField>("ActVfxPrefabPicker");
                Assert.That(picker, Is.Not.Null);
                Assert.That(picker.objectType, Is.EqualTo(typeof(GameObject)));
                Assert.That(picker.allowSceneObjects, Is.False);
                var pathField = root.Q<TextField>("ActVfxPrefabPathField");
                Assert.That(pathField, Is.Not.Null);
                Assert.That(pathField.isDelayed, Is.True);
                Assert.That(root.Q<Button>("ActVfxClearPrefabButton"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActVfxPrefabInfo"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActVfxSpeedField"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActVfxRateInfo"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActVfxHint"), Is.Not.Null);
                Assert.That(root is IActNodeInspectorRefresh, Is.True);

                var nodeProperty = ActNodeProperties.Find(vfxSerialized, 0, 0);
                Assert.That(nodeProperty.FindPropertyRelative("prefab").FindPropertyRelative("assetPath"), Is.Not.Null);
                Assert.That(nodeProperty.FindPropertyRelative("speedMultiplier").propertyType, Is.EqualTo(SerializedPropertyType.Float));

                // D = 2.5（2+0.5 vs 1），L=2，speed=1 → simulationSpeed = 1.25。
                Assert.That(vfxEditor.NaturalDuration, Is.EqualTo(2.5f).Within(1e-4f));
                Assert.That(vfxEditor.ParticleSystemCount, Is.EqualTo(2));
                Assert.That(vfxEditor.EffectiveRate, Is.EqualTo(1.25f).Within(1e-4f));
                Assert.That(root.Q<Label>("ActVfxPrefabInfo").text, Does.Contain("自然时长 D = max(main.duration + max(main.startDelay)) = 2.5 s")
                    .And.Contain("2 个 ParticleSystem"));
                Assert.That(root.Q<Label>("ActVfxRateInfo").text, Does.Contain("节点时长 L = 2 s").And.Contain("speedMultiplier = 1")
                    .And.Contain("自然时长 D = 2.5 s").And.Contain("有效 simulationSpeed = 1.25"));
                Assert.That(picker.value, Is.SameAs(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)));
                Assert.That(pathField.value, Is.EqualTo(prefabPath));
            }
        }

        // ---------------------------------------------------------------- 音效面板

        [Test]
        public void AudioInspector_ClipPicker_ShowsNaturalDuration_EditsViaSerializedProperty_AndUndoRedo()
        {
            var node = Audio("audio", string.Empty, 0f, 2.5f);
            AddTrack(node);
            var editor = CreateAudioEditor(out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var picker = root.Q<ObjectField>("ActAudioClipPicker");
                var pathField = root.Q<TextField>("ActAudioClipPathField");
                var clipInfo = root.Q<Label>("ActAudioClipInfo");
                var rateInfo = root.Q<Label>("ActAudioRateInfo");

                // 选择既有 AudioClip → 写入 clip.assetPath（SerializedProperty + Undo），显示自然时长（仅显示）。
                Assert.That(editor.SelectClip(_clip), Is.True);
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath));
                Assert.That(EditorUtility.IsDirty(Asset), Is.True);
                Assert.That(picker.value, Is.SameAs(_clip));
                Assert.That(pathField.value, Is.EqualTo(_clipPath));
                Assert.That(editor.NaturalDuration, Is.EqualTo(_clip.length).Within(1e-4f));
                Assert.That(clipInfo.text, Does.Contain("自然时长 = clip.length = " + F(_clip.length) + " s").And.Contain(_clip.name)
                    .And.Contain("仅用于显示"));
                Assert.That(clipInfo.style.color.value, Is.EqualTo(new Color(0.55f, 0.85f, 0.62f, 1f)));
                Assert.That(rateInfo.text, Does.Contain("生效音量 = clamp(volume, 0, 1) = 1")
                    .And.Contain("pitch 固定 1").And.Contain("不做时长拉伸").And.Contain("自然时长 D = " + F(_clip.length)));
                Assert.That(node.length, Is.EqualTo(2.5f), "选择 AudioClip 不得改写 length。");
                Assert.That(node.volume, Is.EqualTo(1f));
                Assert.That(node.loop, Is.False);

                // Undo / Redo 选择器写入。
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(node.clip.assetPath, Is.Empty, "Undo 恢复空路径。");
                Assert.That(node.length, Is.EqualTo(2.5f));
                Undo.PerformRedo();
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath), "Redo 恢复所选路径。");
                editor.RefreshDerived();
                Assert.That(editor.NaturalDuration, Is.EqualTo(_clip.length).Within(1e-4f));

                // 手填不存在的路径：警告 + 自然时长未知；仍不改写 length。
                Assert.That(editor.SetClipPath("Assets/Does/Not/Exist_Act08.wav"), Is.True);
                Assert.That(node.clip.assetPath, Is.EqualTo("Assets/Does/Not/Exist_Act08.wav"));
                Assert.That(clipInfo.text, Does.Contain("找不到 AudioClip 资产").And.Contain("Assets/Does/Not/Exist_Act08.wav")
                    .And.Contain("加载会失败"));
                Assert.That(clipInfo.style.color.value, Is.EqualTo(new Color(1f, 0.76f, 0.36f, 1f)));
                Assert.That(editor.NaturalDuration, Is.Zero);
                Assert.That(picker.value, Is.Null);
                Assert.That(node.length, Is.EqualTo(2.5f));

                // 两侧空白 trim。
                Assert.That(editor.SetClipPath("  " + _clipPath + "  "), Is.True);
                Assert.That(node.clip.assetPath, Is.EqualTo(_clipPath), "assetPath 以 trim 后存储。");
                Assert.That(picker.value, Is.SameAs(_clip));

                // 清除按钮：只清路径，不动 length。
                ActAnimationUiTest.Click(root.Q<Button>("ActAudioClearClipButton"));
                Assert.That(node.clip.assetPath, Is.Empty);
                Assert.That(node.length, Is.EqualTo(2.5f));
                Assert.That(clipInfo.text, Does.Contain("未指定音频片段"));
                Assert.That(picker.value, Is.Null);
                Assert.That(editor.NaturalDuration, Is.Zero);

                // 再次选择，随后改 volume / loop（SerializedProperty + Undo/Redo），显示生效音量与循环，不改 length。
                Assert.That(editor.SelectClip(_clip), Is.True);
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                Undo.IncrementCurrentGroup();
                nodeProperty.FindPropertyRelative("volume").floatValue = 0.25f;
                nodeProperty.FindPropertyRelative("loop").boolValue = true;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();
                Assert.That(node.volume, Is.EqualTo(0.25f).Within(1e-5f));
                Assert.That(node.loop, Is.True);
                Assert.That(editor.EffectiveVolume, Is.EqualTo(0.25f).Within(1e-5f));
                Assert.That(rateInfo.text, Does.Contain("生效音量 = clamp(volume, 0, 1) = 0.25").And.Contain("循环播放"));
                Assert.That(node.length, Is.EqualTo(2.5f), "改音量/循环不得改写 length（音效不参与时长拉伸）。");
                Assert.That(editor.NaturalDuration, Is.EqualTo(_clip.length).Within(1e-4f));

                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                editor.RefreshDerived();
                Assert.That(node.volume, Is.EqualTo(1f));
                Assert.That(node.loop, Is.False);
                Assert.That(node.length, Is.EqualTo(2.5f));

                // 公共区 length 改动 → 刷新派生显示：音效自然时长与生效音量不变、没有拉伸倍率。
                Undo.IncrementCurrentGroup();
                nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                nodeProperty.FindPropertyRelative("length").floatValue = 4f;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();
                Assert.That(node.length, Is.EqualTo(4f));
                Assert.That(editor.NaturalDuration, Is.EqualTo(_clip.length).Within(1e-4f), "音效自然时长不随 length 变化。");
                Assert.That(rateInfo.text, Does.Not.Contain("有效倍率").And.Contain("pitch 固定 1"));
            }
        }

        [Test]
        public void AudioInspector_VolumeOutOfRange_ClampsAndWarns_NaNIsError()
        {
            AddTrack(Audio("audio", _clipPath, 0f, 1f, volume: 1.5f, loop: false));
            var editor = CreateAudioEditor(out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var rateInfo = root.Q<Label>("ActAudioRateInfo");
                Assert.That(editor.EffectiveVolume, Is.EqualTo(1f), "越界音量在播放时钳制到 1。");
                Assert.That(rateInfo.text, Does.Contain("volume 超出 0..1").And.Contain("当前 1.5").And.Contain("Warning")
                    .And.Contain("钳制为 1").And.Contain("自然时长 D"));
                Assert.That(rateInfo.style.color.value, Is.EqualTo(new Color(1f, 0.76f, 0.36f, 1f)));

                // 负值：钳制为 0，仍为 Warning。
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                nodeProperty.FindPropertyRelative("volume").floatValue = -0.5f;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();
                Assert.That(editor.EffectiveVolume, Is.Zero);
                Assert.That(rateInfo.text, Does.Contain("当前 -0.5").And.Contain("钳制为 0"));

                // NaN：Error 文案，生效音量 0。
                nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                nodeProperty.FindPropertyRelative("volume").floatValue = float.NaN;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();
                Assert.That(editor.EffectiveVolume, Is.Zero);
                Assert.That(rateInfo.text, Does.Contain("NaN").And.Contain("Error"));
                Assert.That(rateInfo.style.color.value, Is.EqualTo(new Color(1f, 0.46f, 0.42f, 1f)));
            }
        }

        // ---------------------------------------------------------------- 特效面板

        [Test]
        public void VfxInspector_ShowsDurationDAndSimulationSpeed_Ratio2To1OnLength_AndLiveRefresh()
        {
            var prefabPath = CreatePrefabAsset(new ParticleSpec(2f, 0.5f), new ParticleSpec(1f)); // D = 2.5
            var node = Vfx("vfx", prefabPath, 0f, 2f, 1f);
            AddTrack(node);
            var editor = CreateVfxEditor(out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var prefabInfo = root.Q<Label>("ActVfxPrefabInfo");
                var rateInfo = root.Q<Label>("ActVfxRateInfo");

                Assert.That(prefabInfo.text, Does.Contain("自然时长 D = max(main.duration + max(main.startDelay)) = 2.5 s")
                    .And.Contain("2 个 ParticleSystem"));
                Assert.That(prefabInfo.style.color.value, Is.EqualTo(new Color(0.55f, 0.85f, 0.62f, 1f)));
                Assert.That(editor.NaturalDuration, Is.EqualTo(2.5f).Within(1e-4f));
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.25f).Within(1e-4f)); // 1 × 2.5 / 2
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 2 s").And.Contain("speedMultiplier = 1")
                    .And.Contain("自然时长 D = 2.5 s").And.Contain("有效 simulationSpeed = 1.25"));
                Assert.That(rateInfo.style.color.value, Is.EqualTo(new Color(0.55f, 0.85f, 0.62f, 1f)));

                // 公共区 length 2 → 4：经 IActNodeInspectorRefresh（窗口调用 RefreshDerived）立即重算，倍率 1.25 → 0.625（2:1）。
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                Undo.IncrementCurrentGroup();
                nodeProperty.FindPropertyRelative("length").floatValue = 4f;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();
                Assert.That(node.length, Is.EqualTo(4f));
                Assert.That(editor.EffectiveRate, Is.EqualTo(0.625f).Within(1e-4f));
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 4 s").And.Contain("有效 simulationSpeed = 0.625"));
                Assert.That(editor.EffectiveRate * 2f, Is.EqualTo(1.25f).Within(1e-4f), "length 4s 的倍率是 2s 的一半。");

                // 改 speedMultiplier = 2（PropertyField 写入 + Undo）：1 × 2 × 2.5 / 4 = 1.25；length 不被改写。
                Undo.IncrementCurrentGroup();
                nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                nodeProperty.FindPropertyRelative("speedMultiplier").floatValue = 2f;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();
                Assert.That(node.speedMultiplier, Is.EqualTo(2f));
                Assert.That(node.length, Is.EqualTo(4f), "改 speedMultiplier 不得改写 length。");
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.25f).Within(1e-4f));
                Assert.That(rateInfo.text, Does.Contain("speedMultiplier = 2").And.Contain("有效 simulationSpeed = 1.25"));

                // Undo 两次：speedMultiplier 回 1，length 回 2 → 倍率回 1.25。
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Undo.PerformUndo();
                editor.RefreshDerived();
                Assert.That(node.speedMultiplier, Is.EqualTo(1f));
                Assert.That(node.length, Is.EqualTo(2f));
                Assert.That(editor.EffectiveRate, Is.EqualTo(1.25f).Within(1e-4f));
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 2 s").And.Contain("有效 simulationSpeed = 1.25"));
            }
        }

        [Test]
        public void VfxInspector_PrefabPicker_PathClear_MissingAndNoParticlePrefab_UndoRedo()
        {
            var prefabPath = CreatePrefabAsset(new ParticleSpec(1f));
            var plainPath = CreatePrefabAsset(); // 无 ParticleSystem
            var node = Vfx("vfx", string.Empty, 0f, 3f, 1f);
            AddTrack(node);
            var editor = CreateVfxEditor(out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                var picker = root.Q<ObjectField>("ActVfxPrefabPicker");
                var pathField = root.Q<TextField>("ActVfxPrefabPathField");
                var prefabInfo = root.Q<Label>("ActVfxPrefabInfo");
                var rateInfo = root.Q<Label>("ActVfxRateInfo");

                // 空路径：Error 提示，无倍率。
                Assert.That(prefabInfo.text, Does.Contain("未指定特效 Prefab").And.Contain("校验 Error"));
                Assert.That(rateInfo.text, Does.Contain("节点时长 L = 3 s").And.Contain("选定特效 Prefab 后显示"));
                Assert.That(picker.value, Is.Null);
                Assert.That(pathField.value, Is.Empty);

                var prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                Assert.That(editor.SelectPrefab(prefabAsset), Is.True);
                Assert.That(node.prefab.assetPath, Is.EqualTo(prefabPath));
                Assert.That(EditorUtility.IsDirty(Asset), Is.True);
                Assert.That(picker.value, Is.SameAs(prefabAsset));
                Assert.That(pathField.value, Is.EqualTo(prefabPath));
                Assert.That(editor.NaturalDuration, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(editor.ParticleSystemCount, Is.EqualTo(1));
                Assert.That(editor.EffectiveRate, Is.EqualTo(1f / 3f).Within(1e-5f), "D=1, L=3, speed=1 → 0.333。");
                Assert.That(rateInfo.text, Does.Contain("有效 simulationSpeed = 0.333").And.Contain("D = 1 s"));
                Assert.That(node.length, Is.EqualTo(3f), "选择 Prefab 不得改写 length。");
                Assert.That(node.speedMultiplier, Is.EqualTo(1f));

                // Undo / Redo 选择器写入。
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(node.prefab.assetPath, Is.Empty, "Undo 恢复空路径。");
                Assert.That(node.length, Is.EqualTo(3f));
                Undo.PerformRedo();
                Assert.That(node.prefab.assetPath, Is.EqualTo(prefabPath));
                editor.RefreshDerived();
                Assert.That(editor.EffectiveRate, Is.EqualTo(1f / 3f).Within(1e-5f));

                // 手填不存在路径：警告 + 倍率未知；不改写 length。
                Assert.That(editor.SetPrefabPath("Assets/Does/Not/Exist_Act08.prefab"), Is.True);
                Assert.That(node.prefab.assetPath, Is.EqualTo("Assets/Does/Not/Exist_Act08.prefab"));
                Assert.That(prefabInfo.text, Does.Contain("找不到 Prefab 资产").And.Contain("Assets/Does/Not/Exist_Act08.prefab")
                    .And.Contain("加载会失败"));
                Assert.That(prefabInfo.style.color.value, Is.EqualTo(new Color(1f, 0.76f, 0.36f, 1f)));
                Assert.That(editor.EffectiveRate, Is.Zero);
                Assert.That(rateInfo.text, Does.Contain("Prefab 资产未知"));
                Assert.That(picker.value, Is.Null);

                // 两侧空白 trim。
                Assert.That(editor.SetPrefabPath("  " + prefabPath + "  "), Is.True);
                Assert.That(node.prefab.assetPath, Is.EqualTo(prefabPath));
                Assert.That(picker.value, Is.SameAs(prefabAsset));

                // 无粒子系统 Prefab：Warning 提示、不阻塞、不设置 simulationSpeed。
                Assert.That(editor.SetPrefabPath(plainPath), Is.True);
                Assert.That(editor.ParticleSystemCount, Is.Zero);
                Assert.That(editor.NaturalDuration, Is.Zero);
                Assert.That(prefabInfo.text, Does.Contain("没有 ParticleSystem").And.Contain("原样实例化"));
                Assert.That(prefabInfo.style.color.value, Is.EqualTo(new Color(1f, 0.76f, 0.36f, 1f)));
                Assert.That(rateInfo.text, Does.Contain("不设置 simulationSpeed").And.Contain("原样实例化"));
                Assert.That(rateInfo.style.color.value, Is.EqualTo(new Color(1f, 0.76f, 0.36f, 1f)));
                Assert.That(node.length, Is.EqualTo(3f));

                // 非法 speedMultiplier：Error 提示。
                Assert.That(editor.SetPrefabPath(prefabPath), Is.True);
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                nodeProperty.FindPropertyRelative("speedMultiplier").floatValue = 0f;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();
                Assert.That(rateInfo.text, Does.Contain("speedMultiplier 必须为正的有限数值").And.Contain("Error"));
                Assert.That(rateInfo.style.color.value, Is.EqualTo(new Color(1f, 0.46f, 0.42f, 1f)));

                nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                nodeProperty.FindPropertyRelative("speedMultiplier").floatValue = 1f;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                editor.RefreshDerived();

                // 清除按钮：只清路径，不动 length/speedMultiplier。
                ActAnimationUiTest.Click(root.Q<Button>("ActVfxClearPrefabButton"));
                Assert.That(node.prefab.assetPath, Is.Empty);
                Assert.That(node.length, Is.EqualTo(3f));
                Assert.That(node.speedMultiplier, Is.EqualTo(1f));
                Assert.That(prefabInfo.text, Does.Contain("未指定特效 Prefab"));
                Assert.That(editor.EffectiveRate, Is.Zero);
                Assert.That(picker.value, Is.Null);
            }
        }

        // ---------------------------------------------------------------- PlayModeOnly 标记可被 UI 识别

        [Test]
        public void PlayModeOnlyMarkers_AreRecognizedByInspectorBadge_TimelineTooltip_AndRegistry()
        {
            Assert.That(ActNodeDescriptor.PlayModePreviewText, Is.EqualTo("需 Play 模式预览"));

            // 1) 描述符/注册表：两节点 PlayModeOnly=true，节点库/面板/时间轴共用同一标记文案。
            foreach (var node in new ActNode[] { new ActAudioNode(), new ActVfxPrefabNode() })
            {
                var descriptor = ActNodeRegistry.Find(node.GetType());
                Assert.That(descriptor, Is.Not.Null);
                Assert.That(descriptor.PlayModeOnly, Is.True, node.GetType().Name + " 必须声明 PlayModeOnly。");
                Assert.That(descriptor.PlayModePreviewMarker, Is.EqualTo("需 Play 模式预览"));
                Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(node), Is.EqualTo("需 Play 模式预览"));
                Assert.That(ActNodeRegistry.IsPlayModeOnly(node), Is.True);
            }

            // 可执行节点（动画/事件键）不显示 Play 模式标记；未知类型也不显示。
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(new ActAnimationNode()), Is.Null);
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(null), Is.Null);

            // 2) 真实属性面板徽标构建：Play 模式节点得到显著徽标（name/text/tooltip 均含「需 Play 模式预览」），可执行节点为 null。
            var audioBadge = ActEditorWindow.CreatePlayOnlyInspectorBadge(ActNodeRegistry.Find<ActAudioNode>());
            Assert.That(audioBadge, Is.Not.Null);
            Assert.That(audioBadge.name, Is.EqualTo("ActInspectorPlayOnlyBadge"));
            Assert.That(audioBadge.text, Does.Contain("需 Play 模式预览").And.Contain("仅 Play 模式执行").And.Contain("EditMode 下只校验"));
            Assert.That(audioBadge.tooltip, Does.Contain("需 Play 模式预览").And.Contain("不会实例化/播放"));
            var vfxBadge = ActEditorWindow.CreatePlayOnlyInspectorBadge(ActNodeRegistry.Find<ActVfxPrefabNode>());
            Assert.That(vfxBadge, Is.Not.Null);
            Assert.That(vfxBadge.text, Does.Contain("需 Play 模式预览"));
            Assert.That(vfxBadge.name, Is.EqualTo(audioBadge.name));
            Assert.That(ActEditorWindow.CreatePlayOnlyInspectorBadge(ActNodeRegistry.Find<ActAnimationNode>()), Is.Null,
                "可执行节点不显示 Play 模式徽标。");
            Assert.That(ActEditorWindow.CreatePlayOnlyInspectorBadge(null), Is.Null);

            // 3) 时间轴悬停 tooltip 构建：音效/特效块带「需 Play 模式预览」行，动画块不带。
            Asset.tracks.Clear();
            var audio = Audio("audio", _clipPath, 0f, 1f);
            var vfx = Vfx("vfx", "fx/a.prefab", 0f, 1f);
            var anim = new ActAnimationNode
            {
                id = "anim",
                clip = new AssetPath<AnimationClip> { assetPath = "clip.anim" },
                start = 0f,
                length = 1f
            };
            AddTrack(audio);
            AddTrack(vfx);
            AddTrack(anim);

            var audioTip = ActEditorWindow.DescribeTimelineHoverTooltip(Asset, new ActNodeRef(0, 0), ActDragMode.Move, null);
            Assert.That(audioTip, Does.Contain("音效").And.Contain("需 Play 模式预览").And.Contain("仅 Play 模式执行"));
            var vfxTip = ActEditorWindow.DescribeTimelineHoverTooltip(Asset, new ActNodeRef(1, 0), ActDragMode.Move, null);
            Assert.That(vfxTip, Does.Contain("特效 Prefab").And.Contain("需 Play 模式预览").And.Contain("不实例化/不播放"));
            var animTip = ActEditorWindow.DescribeTimelineHoverTooltip(Asset, new ActNodeRef(2, 0), ActDragMode.Move, null);
            Assert.That(animTip, Does.Contain("动画片段").And.Not.Contain("需 Play 模式预览"));
            Assert.That(ActEditorWindow.DescribeTimelineHoverTooltip(Asset, new ActNodeRef(9, 9), ActDragMode.Move, null), Is.Null);
        }
    }
}
