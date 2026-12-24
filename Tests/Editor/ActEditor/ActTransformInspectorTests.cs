using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PowerCellStudio.Act;
using PowerCellStudio.Editor.Act;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Tests
{
    /// <summary>
    /// 06 Transform 节点属性面板接缝（EditMode）：
    ///  - 自动字段契约：Transform 节点不注册自定义绘制器，走通用自动字段面板；全部 6 个公开字段（channel / space /
    ///    fromValue / toValue / curve / endBehavior）都被列出、有显示标签且类型正确；
    ///  - 经 SerializedProperty 修改全部字段立即写入节点并标脏，Undo / Redo 可用（与 PropertyField 写入路径一致）；
    ///  - 通过序列化路径把节点改成 World + Scale 会被校验报 Error 且拒绝播放，改回 Local 即可播放（面板编辑 → 校验闭环）；
    ///  - 通用自动面板会为 Transform 字段创建 PropertyField（在真实 ActEditorWindow 中截图为人工证据）。
    /// </summary>
    public class ActTransformInspectorTests
    {
        private ActAsset _asset;
        private GameObject _target;
        private Transform _transform;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _target = new GameObject("Act06_InspectorTest_Target");
            _transform = _target.transform;
            _transform.localPosition = new Vector3(1f, 2f, 3f);
            _transform.localRotation = Quaternion.identity;
            _transform.localScale = new Vector3(2f, 3f, 4f);
            ActNodeInspectorRegistry.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearUndo(_asset);
            if (_asset != null)
            {
                Object.DestroyImmediate(_asset);
            }

            if (_target != null)
            {
                Object.DestroyImmediate(_target);
            }

            ActNodeInspectorRegistry.Clear();
        }

        private ActTransformNode AddNode(ActTransformNode node = null)
        {
            var created = node ?? new ActTransformNode { id = "transform-node" };
            _asset.tracks[0].nodes.Add(created);
            return created;
        }

        private static SerializedObject CreateSerialized(ActAsset asset)
        {
            var serialized = new SerializedObject(asset);
            serialized.Update();
            return serialized;
        }

        private static string Describe(IEnumerable<ActProblem> problems)
        {
            return string.Join(" | ", problems.Select(p =>
                (p.IsError ? "Error" : "Warning") + " T" + p.TrackIndex + " N" + p.NodeIndex + " [" + p.NodeId + "]: " +
                p.Message));
        }

        // ---------------------------------------------------------------- 自动字段契约

        [Test]
        public void AutoInspector_IsUsedForTransformNode_AndExposesAllSixFieldsWithLabels()
        {
            // No custom inspector is registered for Transform: the generic auto-field panel is the contract.
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActTransformNode)), Is.Null);
            Assert.That(ActNodeInspectorRegistry.TryResolve(typeof(ActTransformNode), out var resolved, out var error), Is.True);
            Assert.That(resolved, Is.Null);
            Assert.That(error, Is.Null);

            AddNode();
            using var serialized = CreateSerialized(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(nodeProperty, Is.Not.Null);
            var fields = ActNodeProperties.Fields(nodeProperty).ToList();
            var byName = fields.ToDictionary(p => p.name);

            Assert.That(byName.Keys, Is.EquivalentTo(new[]
            {
                "channel", "space", "fromValue", "toValue", "curve", "endBehavior"
            }), "Every public Transform field must be listed by the auto-field enumeration.");
            Assert.That(byName.ContainsKey("id"), Is.False);
            Assert.That(byName.ContainsKey("start"), Is.False);
            Assert.That(byName.ContainsKey("length"), Is.False);
            Assert.That(fields.Count, Is.EqualTo(6));

            Assert.That(byName["channel"].propertyType, Is.EqualTo(SerializedPropertyType.Enum));
            Assert.That(byName["space"].propertyType, Is.EqualTo(SerializedPropertyType.Enum));
            Assert.That(byName["fromValue"].propertyType, Is.EqualTo(SerializedPropertyType.Vector3));
            Assert.That(byName["toValue"].propertyType, Is.EqualTo(SerializedPropertyType.Vector3));
            Assert.That(byName["curve"].propertyType, Is.EqualTo(SerializedPropertyType.AnimationCurve));
            Assert.That(byName["endBehavior"].propertyType, Is.EqualTo(SerializedPropertyType.Enum));

            // Every auto field has a Unity-nicified display label (what the generic panel passes to PropertyField).
            foreach (var property in fields)
            {
                Assert.That(property.displayName, Is.Not.Null.And.Not.Empty,
                    "Auto field " + property.name + " must have a display label.");
            }

            // Enum options are exactly the documented ones (so invalid values cannot be picked from the UI).
            var channelOptions = byName["channel"].enumNames;
            Assert.That(channelOptions, Is.EquivalentTo(new[] { "Position", "EulerRotation", "Scale" }));
            var spaceOptions = byName["space"].enumNames;
            Assert.That(spaceOptions, Is.EquivalentTo(new[] { "Local", "World" }));
            var endOptions = byName["endBehavior"].enumNames;
            Assert.That(endOptions, Is.EquivalentTo(new[] { "Restore", "Keep" }));
        }

        [Test]
        public void AutoInspector_GenericPanel_RendersPropertyFieldsForEveryTransformField()
        {
            // Mirror ActEditorWindow.AddAutoFields: one PropertyField per listed property (no custom drawer).
            AddNode();
            using var serialized = CreateSerialized(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            var container = new VisualElement { name = "ActInspectorFields" };
            foreach (var property in ActNodeProperties.Fields(nodeProperty))
            {
                var field = new UnityEditor.UIElements.PropertyField(property.Copy(), property.displayName)
                {
                    name = "ActField_" + property.name
                };
                UnityEditor.UIElements.BindingExtensions.BindProperty(field, property);
                container.Add(field);
            }

            foreach (var name in new[] { "channel", "space", "fromValue", "toValue", "curve", "endBehavior" })
            {
                Assert.That(container.Q<UnityEditor.UIElements.PropertyField>("ActField_" + name), Is.Not.Null,
                    "Auto fields must render a PropertyField for " + name);
            }

            Assert.That(container.Q<UnityEditor.UIElements.PropertyField>("ActField_id"), Is.Null);
            Assert.That(container.Q<UnityEditor.UIElements.PropertyField>("ActField_start"), Is.Null);
            Assert.That(container.Q<UnityEditor.UIElements.PropertyField>("ActField_length"), Is.Null);
        }

        // ---------------------------------------------------------------- 编辑 + Undo

        [Test]
        public void SerializedEdits_AllTransformFields_UpdateNode_MarkDirty_AndUndoRedo()
        {
            var node = AddNode(new ActTransformNode { id = "edit-all" });
            using var serialized = CreateSerialized(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);

            Undo.IncrementCurrentGroup();
            nodeProperty.FindPropertyRelative("channel").enumValueIndex = (int)ActTransformChannel.EulerRotation;
            nodeProperty.FindPropertyRelative("space").enumValueIndex = (int)ActTransformSpace.World;
            nodeProperty.FindPropertyRelative("fromValue").vector3Value = new Vector3(10f, 20f, 30f);
            nodeProperty.FindPropertyRelative("toValue").vector3Value = new Vector3(40f, 50f, 60f);
            nodeProperty.FindPropertyRelative("curve").animationCurveValue =
                new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 1.5f), new Keyframe(1f, 1f));
            nodeProperty.FindPropertyRelative("endBehavior").enumValueIndex = (int)ActTransformEndBehavior.Keep;
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            Assert.That(EditorUtility.IsDirty(_asset), Is.True, "Field edits mark the Act dirty.");

            var edited = (ActTransformNode)_asset.tracks[0].nodes[0];
            Assert.That(edited.channel, Is.EqualTo(ActTransformChannel.EulerRotation));
            Assert.That(edited.space, Is.EqualTo(ActTransformSpace.World));
            Assert.That(edited.fromValue, Is.EqualTo(new Vector3(10f, 20f, 30f)));
            Assert.That(edited.toValue, Is.EqualTo(new Vector3(40f, 50f, 60f)));
            Assert.That(edited.curve.length, Is.EqualTo(3));
            Assert.That(edited.curve.Evaluate(0.5f), Is.EqualTo(1.5f).Within(1e-4f));
            Assert.That(edited.endBehavior, Is.EqualTo(ActTransformEndBehavior.Keep));

            // Edited values are valid and visible to validation with a target.
            Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty,
                Describe(ActValidator.Validate(_asset, _target)));

            // Undo restores every field; redo reapplies every field.
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            var restored = (ActTransformNode)_asset.tracks[0].nodes[0];
            Assert.That(restored.channel, Is.EqualTo(ActTransformChannel.Position));
            Assert.That(restored.space, Is.EqualTo(ActTransformSpace.Local));
            Assert.That(restored.fromValue, Is.EqualTo(Vector3.zero));
            Assert.That(restored.toValue, Is.EqualTo(Vector3.zero));
            Assert.That(restored.curve.length, Is.EqualTo(2));
            Assert.That(restored.endBehavior, Is.EqualTo(ActTransformEndBehavior.Restore));

            Undo.PerformRedo();
            var redone = (ActTransformNode)_asset.tracks[0].nodes[0];
            Assert.That(redone.channel, Is.EqualTo(ActTransformChannel.EulerRotation));
            Assert.That(redone.space, Is.EqualTo(ActTransformSpace.World));
            Assert.That(redone.fromValue, Is.EqualTo(new Vector3(10f, 20f, 30f)));
            Assert.That(redone.toValue, Is.EqualTo(new Vector3(40f, 50f, 60f)));
            Assert.That(redone.curve.length, Is.EqualTo(3));
            Assert.That(redone.endBehavior, Is.EqualTo(ActTransformEndBehavior.Keep));
        }

        [Test]
        public void SerializedEdit_WorldScale_ValidationReportsError_AndFixingToLocalPlays()
        {
            var node = AddNode(new ActTransformNode
            {
                id = "panel-edit",
                fromValue = new Vector3(1f, 1f, 1f),
                toValue = new Vector3(5f, 5f, 5f),
                start = 0f,
                length = 1f
            });
            using var serialized = CreateSerialized(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty, "Default Local Position is valid.");

            // Edit through the serialized path exactly like the auto panel: choose Scale + World.
            Undo.IncrementCurrentGroup();
            nodeProperty.FindPropertyRelative("channel").enumValueIndex = (int)ActTransformChannel.Scale;
            nodeProperty.FindPropertyRelative("space").enumValueIndex = (int)ActTransformSpace.World;
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            Assert.That(node.channel, Is.EqualTo(ActTransformChannel.Scale));
            Assert.That(node.space, Is.EqualTo(ActTransformSpace.World));

            var errors = ActValidator.Validate(_asset, _target).Where(p => p.IsError).ToList();
            Assert.That(errors.Any(p => p.NodeId == "panel-edit" && p.TrackIndex == 0 && p.NodeIndex == 0 &&
                                         p.Message.Contains("世界") && p.Message.Contains("Scale")), Is.True, Describe(errors));

            var runner = _target.AddComponent<ActRunner>();
            runner.AutoUpdate = false;
            try
            {
                Assert.That(runner.Play(_asset), Is.True, Describe(runner.Problems));
                Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing), "World Scale 只禁用该节点，不阻塞整条。");
                Assert.That(runner.LastError, Is.Null);
                Assert.That(runner.Problems.Any(p => p.IsError && p.Scope == ActProblemScope.Node && !p.BlocksPlayback &&
                                                    p.NodeId == "panel-edit" && p.Message.Contains("世界")), Is.True,
                    Describe(runner.Problems));
                runner.Tick(0.5f);
                Assert.That(runner.State, Is.EqualTo(ActRunnerState.Playing), "被跳过的坏节点不影响时间线推进。");
                runner.Stop();
                Assert.That(_transform.localScale, Is.EqualTo(new Vector3(2f, 3f, 4f)), "Disabled World Scale node must not write localScale.");
            }
            finally
            {
                Object.DestroyImmediate(runner);
            }

            Assert.That(serialized.UpdateIfRequiredOrScript(), Is.True);
            nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Undo.IncrementCurrentGroup();
            nodeProperty.FindPropertyRelative("space").enumValueIndex = (int)ActTransformSpace.Local;
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            Assert.That(node.space, Is.EqualTo(ActTransformSpace.Local));
            Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty,
                "Changing Space back to Local makes the Scale node valid: " + Describe(ActValidator.Validate(_asset, _target)));

            var runner2 = _target.AddComponent<ActRunner>();
            runner2.AutoUpdate = false;
            try
            {
                Assert.That(runner2.Play(_asset), Is.True, Describe(runner2.Problems));
                runner2.Tick(0.5f);
                Assert.That(_transform.localScale.x, Is.EqualTo(3f).Within(1e-4f), "Local Scale u=0.5: 1 + (5-1)*0.5 = 3.");
                Assert.That(_transform.localScale.y, Is.EqualTo(3f).Within(1e-4f));
                Assert.That(_transform.localScale.z, Is.EqualTo(3f).Within(1e-4f));
                runner2.Stop();
                Assert.That(_transform.localScale, Is.EqualTo(new Vector3(2f, 3f, 4f)),
                    "Stop restores the original localScale exactly.");
            }
            finally
            {
                Object.DestroyImmediate(runner2);
            }
        }
    }
}
