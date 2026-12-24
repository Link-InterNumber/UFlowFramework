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
    /// 09 受力节点属性面板与 PlayModeOnly UI 标记接缝（EditMode）：
    ///  - 两个受力节点都不需要自定义绘制器：走 03 的通用自动字段面板（每个公开字段一个 PropertyField）；
    ///  - 自动字段恰好是 mode / force / forceMode / usePoint / point 五个，类型、标签、枚举选项正确；
    ///  - 经 SerializedProperty 修改全部字段立即写入节点并标脏、Undo / Redo 生效；编辑后的非法组合被校验报 Error；
    ///  - PlayModeOnly 标记可被 UI 识别：描述符「需 Play 模式预览」、真实属性面板徽标、真实时间轴悬停 tooltip、节点库搜索。
    /// </summary>
    public class ActRigidbodyForceInspectorTests
    {
        private ActAsset _asset;
        private GameObject _target;
        private GameObject _target2D;
        private Rigidbody _body;
        private Rigidbody2D _body2D;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _asset.tracks.Clear();
            _target = new GameObject("Act09_InspectorTarget");
            _body = _target.AddComponent<Rigidbody>();
            _body.useGravity = false;
            // Unity 6000 中同一 GameObject 不能同时挂 Rigidbody 与 Rigidbody2D：2D 用独立目标。
            _target2D = new GameObject("Act09_InspectorTarget2D");
            _body2D = _target2D.AddComponent<Rigidbody2D>();
            _body2D.gravityScale = 0f;
            ActNodeInspectorRegistry.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearUndo(_asset);
            if (_asset != null)
            {
                UnityEngine.Object.DestroyImmediate(_asset);
            }

            if (_target != null)
            {
                UnityEngine.Object.DestroyImmediate(_target);
            }

            if (_target2D != null)
            {
                UnityEngine.Object.DestroyImmediate(_target2D);
            }

            ActNodeInspectorRegistry.Clear();
        }

        private T AddNode<T>(T node) where T : ActNode
        {
            var track = ActTrack.CreateDefault(_asset.tracks.Count + 1);
            track.nodes.Add(node);
            _asset.tracks.Add(track);
            return node;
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

        private static void SetEnumByName(SerializedProperty property, string option)
        {
            var index = Array.IndexOf(property.enumNames, option);
            Assert.That(index, Is.GreaterThanOrEqualTo(0),
                "枚举缺少选项 " + option + "；实际选项：" + string.Join(", ", property.enumNames));
            property.enumValueIndex = index;
        }

        // ---------------------------------------------------------------- 自动字段契约

        [Test]
        public void AutoInspector_IsUsedForBothForceNodes_NoCustomDrawerRequired()
        {
            foreach (var type in new[] { typeof(ActRigidbodyForceNode), typeof(ActRigidbody2DForceNode) })
            {
                Assert.That(ActNodeInspectorRegistry.Resolve(type), Is.Null,
                    type.Name + " 走通用自动字段面板（无需内置或自定义绘制器）。");
                Assert.That(ActNodeInspectorRegistry.TryResolve(type, out var resolved, out var error), Is.True);
                Assert.That(resolved, Is.Null);
                Assert.That(error, Is.Null);
            }
        }

        [Test]
        public void AutoFields_ExposeAllFiveFields_WithTypesLabelsAndEnumOptions()
        {
            AddNode(new ActRigidbodyForceNode { id = "force-3d", force = new Vector3(1f, 2f, 3f) });
            AddNode(new ActRigidbody2DForceNode { id = "force-2d", force = new Vector3(1f, 2f, 0f) });
            using var serialized = CreateSerialized(_asset);

            var expectedNames = new[] { "mode", "force", "forceMode", "usePoint", "point" };

            // 3D
            var property3D = ActNodeProperties.Find(serialized, 0, 0);
            var fields3D = ActNodeProperties.Fields(property3D).ToList();
            var byName3D = fields3D.ToDictionary(p => p.name);
            Assert.That(byName3D.Keys, Is.EquivalentTo(expectedNames), "3D 受力字段应恰好为 5 个公开字段。");
            Assert.That(fields3D.Count, Is.EqualTo(5));
            Assert.That(byName3D.ContainsKey("id"), Is.False);
            Assert.That(byName3D.ContainsKey("start"), Is.False);
            Assert.That(byName3D.ContainsKey("length"), Is.False);
            Assert.That(byName3D["mode"].propertyType, Is.EqualTo(SerializedPropertyType.Enum));
            Assert.That(byName3D["force"].propertyType, Is.EqualTo(SerializedPropertyType.Vector3));
            Assert.That(byName3D["forceMode"].propertyType, Is.EqualTo(SerializedPropertyType.Enum));
            Assert.That(byName3D["usePoint"].propertyType, Is.EqualTo(SerializedPropertyType.Boolean));
            Assert.That(byName3D["point"].propertyType, Is.EqualTo(SerializedPropertyType.Vector3));
            Assert.That(byName3D["mode"].enumNames, Is.EquivalentTo(new[] { "Continuous", "Instant" }));
            Assert.That(byName3D["forceMode"].enumNames,
                Is.EquivalentTo(new[] { "Force", "Acceleration", "Impulse", "VelocityChange" }));
            foreach (var field in fields3D)
            {
                Assert.That(field.displayName, Is.Not.Null.And.Not.Empty, "自动字段 " + field.name + " 应有显示标签。");
            }

            // 2D
            var property2D = ActNodeProperties.Find(serialized, 1, 0);
            var fields2D = ActNodeProperties.Fields(property2D).ToList();
            var byName2D = fields2D.ToDictionary(p => p.name);
            Assert.That(byName2D.Keys, Is.EquivalentTo(expectedNames), "2D 受力字段应恰好为 5 个公开字段。");
            Assert.That(fields2D.Count, Is.EqualTo(5));
            Assert.That(byName2D["mode"].propertyType, Is.EqualTo(SerializedPropertyType.Enum));
            Assert.That(byName2D["force"].propertyType, Is.EqualTo(SerializedPropertyType.Vector3));
            Assert.That(byName2D["forceMode"].propertyType, Is.EqualTo(SerializedPropertyType.Enum));
            Assert.That(byName2D["usePoint"].propertyType, Is.EqualTo(SerializedPropertyType.Boolean));
            Assert.That(byName2D["point"].propertyType, Is.EqualTo(SerializedPropertyType.Vector3));
            Assert.That(byName2D["mode"].enumNames, Is.EquivalentTo(new[] { "Continuous", "Instant" }));
            Assert.That(byName2D["forceMode"].enumNames,
                Is.EqualTo(new[] { "Force", "Acceleration", "Impulse", "VelocityChange" }),
                "2D 受力模式显式提供与 3D 对应的四种语义选项。");
            foreach (var field in fields2D)
            {
                Assert.That(field.displayName, Is.Not.Null.And.Not.Empty, "自动字段 " + field.name + " 应有显示标签。");
            }
        }

        [Test]
        public void AutoFields_GenericPanel_RendersPropertyFieldForEveryField()
        {
            AddNode(new ActRigidbodyForceNode { id = "force-3d" });
            AddNode(new ActRigidbody2DForceNode { id = "force-2d" });
            using var serialized = CreateSerialized(_asset);

            for (var track = 0; track < 2; track++)
            {
                // 复刻 ActEditorWindow.AddAutoFields：每个列出的属性创建一个 PropertyField 并绑定。
                var nodeProperty = ActNodeProperties.Find(serialized, track, 0);
                var container = new VisualElement { name = "ActInspectorFields" };
                foreach (var property in ActNodeProperties.Fields(nodeProperty))
                {
                    var field = new PropertyField(property.Copy(), property.displayName)
                    {
                        name = "ActField_" + property.name
                    };
                    UnityEditor.UIElements.BindingExtensions.BindProperty(field, property);
                    container.Add(field);
                }

                foreach (var name in new[] { "mode", "force", "forceMode", "usePoint", "point" })
                {
                    Assert.That(container.Q<PropertyField>("ActField_" + name), Is.Not.Null,
                        "轨道 " + track + " 的自动字段必须渲染 PropertyField：" + name);
                }

                Assert.That(container.Q<PropertyField>("ActField_id"), Is.Null);
                Assert.That(container.Q<PropertyField>("ActField_start"), Is.Null);
                Assert.That(container.Q<PropertyField>("ActField_length"), Is.Null);
            }
        }

        // ---------------------------------------------------------------- 编辑 + Undo

        [Test]
        public void SerializedEdits_AllFields_3D_UpdateNode_MarkDirty_AndUndoRedo()
        {
            var node = AddNode(new ActRigidbodyForceNode { id = "edit-3d" });
            using var serialized = CreateSerialized(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);

            Undo.IncrementCurrentGroup();
            SetEnumByName(nodeProperty.FindPropertyRelative("mode"), "Instant");
            nodeProperty.FindPropertyRelative("force").vector3Value = new Vector3(1f, 2f, 3f);
            SetEnumByName(nodeProperty.FindPropertyRelative("forceMode"), "Impulse");
            nodeProperty.FindPropertyRelative("usePoint").boolValue = true;
            nodeProperty.FindPropertyRelative("point").vector3Value = new Vector3(4f, 5f, 6f);
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            Assert.That(EditorUtility.IsDirty(_asset), Is.True, "字段编辑应标记 Act 为脏。");

            Assert.That(node.mode, Is.EqualTo(ActForceApplyMode.Instant));
            Assert.That(node.force, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(node.forceMode, Is.EqualTo(ForceMode.Impulse));
            Assert.That(node.usePoint, Is.True);
            Assert.That(node.point, Is.EqualTo(new Vector3(4f, 5f, 6f)));

            var problems = ActValidator.Validate(_asset, _target);
            Assert.That(problems.Where(p => p.IsError), Is.Empty, Describe(problems));

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            var restored = (ActRigidbodyForceNode)_asset.tracks[0].nodes[0];
            Assert.That(restored.mode, Is.EqualTo(ActForceApplyMode.Continuous));
            Assert.That(restored.force, Is.EqualTo(Vector3.zero));
            Assert.That(restored.forceMode, Is.EqualTo(ForceMode.Force));
            Assert.That(restored.usePoint, Is.False);
            Assert.That(restored.point, Is.EqualTo(Vector3.zero));

            Undo.PerformRedo();
            var redone = (ActRigidbodyForceNode)_asset.tracks[0].nodes[0];
            Assert.That(redone.mode, Is.EqualTo(ActForceApplyMode.Instant));
            Assert.That(redone.force, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            Assert.That(redone.forceMode, Is.EqualTo(ForceMode.Impulse));
            Assert.That(redone.usePoint, Is.True);
            Assert.That(redone.point, Is.EqualTo(new Vector3(4f, 5f, 6f)));
        }

        [Test]
        public void SerializedEdits_AllFields_2D_UpdateNode_MarkDirty_AndUndoRedo()
        {
            var node = AddNode(new ActRigidbody2DForceNode { id = "edit-2d" });
            using var serialized = CreateSerialized(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);

            Undo.IncrementCurrentGroup();
            SetEnumByName(nodeProperty.FindPropertyRelative("mode"), "Instant");
            nodeProperty.FindPropertyRelative("force").vector3Value = new Vector3(7f, 8f, 0f);
            SetEnumByName(nodeProperty.FindPropertyRelative("forceMode"), "VelocityChange");
            nodeProperty.FindPropertyRelative("usePoint").boolValue = true;
            nodeProperty.FindPropertyRelative("point").vector3Value = new Vector3(1f, 2f, 0f);
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            Assert.That(EditorUtility.IsDirty(_asset), Is.True, "字段编辑应标记 Act 为脏。");

            Assert.That(node.mode, Is.EqualTo(ActForceApplyMode.Instant));
            Assert.That(node.force, Is.EqualTo(new Vector3(7f, 8f, 0f)));
            Assert.That(node.forceMode, Is.EqualTo(ActForceMode2D.VelocityChange));
            Assert.That(node.usePoint, Is.True);
            Assert.That(node.point, Is.EqualTo(new Vector3(1f, 2f, 0f)));

            var problems = ActValidator.Validate(_asset, _target2D);
            Assert.That(problems.Where(p => p.IsError), Is.Empty, Describe(problems));

            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            var restored = (ActRigidbody2DForceNode)_asset.tracks[0].nodes[0];
            Assert.That(restored.mode, Is.EqualTo(ActForceApplyMode.Continuous));
            Assert.That(restored.force, Is.EqualTo(Vector3.zero));
            Assert.That(restored.forceMode, Is.EqualTo(ActForceMode2D.Force));
            Assert.That(restored.usePoint, Is.False);
            Assert.That(restored.point, Is.EqualTo(Vector3.zero));

            Undo.PerformRedo();
            var redone = (ActRigidbody2DForceNode)_asset.tracks[0].nodes[0];
            Assert.That(redone.mode, Is.EqualTo(ActForceApplyMode.Instant));
            Assert.That(redone.force, Is.EqualTo(new Vector3(7f, 8f, 0f)));
            Assert.That(redone.forceMode, Is.EqualTo(ActForceMode2D.VelocityChange));
            Assert.That(redone.usePoint, Is.True);
            Assert.That(redone.point, Is.EqualTo(new Vector3(1f, 2f, 0f)));
        }

        [Test]
        public void SerializedEdit_InvalidCombination_ReportsError_ThenFixingClearsIt()
        {
            var node = AddNode(new ActRigidbodyForceNode { id = "panel-combo", force = new Vector3(0f, 5f, 0f) });
            using var serialized = CreateSerialized(_asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty,
                "默认 Continuous + Force 合法。");

            // 只把 mode 改为 Instant，forceMode 仍是 Force → 非法组合 Error。
            Undo.IncrementCurrentGroup();
            SetEnumByName(nodeProperty.FindPropertyRelative("mode"), "Instant");
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            var errors = ActValidator.Validate(_asset, _target).Where(p => p.IsError).ToList();
            Assert.That(errors.Count, Is.EqualTo(1), Describe(ActValidator.Validate(_asset, _target)));
            Assert.That(errors[0].NodeId, Is.EqualTo("panel-combo"));
            Assert.That(errors[0].Message, Does.Contain("组合非法"));

            // 面板里再把 forceMode 改成 Impulse → 合法。
            Assert.That(serialized.UpdateIfRequiredOrScript(), Is.True);
            nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Undo.IncrementCurrentGroup();
            SetEnumByName(nodeProperty.FindPropertyRelative("forceMode"), "Impulse");
            Assert.That(serialized.ApplyModifiedProperties(), Is.True);
            Assert.That(node.mode, Is.EqualTo(ActForceApplyMode.Instant));
            Assert.That(node.forceMode, Is.EqualTo(ForceMode.Impulse));
            Assert.That(ActValidator.Validate(_asset, _target), Is.Empty, Describe(ActValidator.Validate(_asset, _target)));
        }

        // ---------------------------------------------------------------- PlayModeOnly 标记可被 UI 识别

        [Test]
        public void PlayModeOnlyMarkers_AreRecognizedByInspectorBadge_TimelineTooltip_AndRegistry()
        {
            Assert.That(ActNodeDescriptor.PlayModePreviewText, Is.EqualTo("需 Play 模式预览"));

            foreach (var node in new ActNode[] { new ActRigidbodyForceNode(), new ActRigidbody2DForceNode() })
            {
                var descriptor = ActNodeRegistry.Find(node.GetType());
                Assert.That(descriptor, Is.Not.Null);
                Assert.That(descriptor.PlayModeOnly, Is.True, node.GetType().Name + " 必须声明 PlayModeOnly。");
                Assert.That(descriptor.PlayModePreviewMarker, Is.EqualTo("需 Play 模式预览"));
                Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(node), Is.EqualTo("需 Play 模式预览"));
                Assert.That(ActNodeRegistry.IsPlayModeOnly(node), Is.True);
            }

            // 可执行节点仍无标记；null 安全。
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(new ActEventKeyNode()), Is.Null);
            Assert.That(ActNodeRegistry.GetPlayModePreviewMarker(null), Is.Null);

            // 1) 真实属性面板徽标构建：显著含「需 Play 模式预览」「仅 Play 模式执行」。
            var badge3D = ActEditorWindow.CreatePlayOnlyInspectorBadge(ActNodeRegistry.Find<ActRigidbodyForceNode>());
            var badge2D = ActEditorWindow.CreatePlayOnlyInspectorBadge(ActNodeRegistry.Find<ActRigidbody2DForceNode>());
            foreach (var badge in new[] { badge3D, badge2D })
            {
                Assert.That(badge, Is.Not.Null);
                Assert.That(badge.name, Is.EqualTo("ActInspectorPlayOnlyBadge"));
                Assert.That(badge.text, Does.Contain("需 Play 模式预览").And.Contain("仅 Play 模式执行").And.Contain("EditMode 下只校验"));
                Assert.That(badge.tooltip, Does.Contain("需 Play 模式预览"));
            }

            Assert.That(ActEditorWindow.CreatePlayOnlyInspectorBadge(ActNodeRegistry.Find<ActEventKeyNode>()), Is.Null,
                "可执行节点不显示 Play 模式徽标。");
            Assert.That(ActEditorWindow.CreatePlayOnlyInspectorBadge(null), Is.Null);

            // 2) 真实时间轴悬停 tooltip 构建：受力节点带「需 Play 模式预览」行，事件键不带。
            AddNode(new ActRigidbodyForceNode { id = "tip-3d", start = 0f, length = 1f, force = new Vector3(5f, 0f, 0f) });
            AddNode(new ActRigidbody2DForceNode { id = "tip-2d", start = 0f, length = 1f, force = new Vector3(5f, 0f, 0f) });
            AddNode(new ActEventKeyNode { id = "tip-event", start = 0f, length = 1f, key = "cue" });

            var tip3D = ActEditorWindow.DescribeTimelineHoverTooltip(_asset, new ActNodeRef(0, 0), ActDragMode.Move, null);
            Assert.That(tip3D, Does.Contain("Rigidbody 受力").And.Contain("需 Play 模式预览").And.Contain("仅 Play 模式执行"));
            var tip2D = ActEditorWindow.DescribeTimelineHoverTooltip(_asset, new ActNodeRef(1, 0), ActDragMode.Move, null);
            Assert.That(tip2D, Does.Contain("Rigidbody2D 受力").And.Contain("需 Play 模式预览").And.Contain("仅 Play 模式执行"));
            var tipEvent = ActEditorWindow.DescribeTimelineHoverTooltip(_asset, new ActNodeRef(2, 0), ActDragMode.Move, null);
            Assert.That(tipEvent, Does.Contain("事件键").And.Not.Contain("需 Play 模式预览"));
            Assert.That(ActEditorWindow.DescribeTimelineHoverTooltip(_asset, new ActNodeRef(9, 9), ActDragMode.Move, null), Is.Null);
        }

        [Test]
        public void Library_PhysicsCategorySearch_ReturnsBothNodes_AsPlayModeOnly()
        {
            var physics = ActNodeRegistry.Search("物理", "").ToList();
            var physicsTypes = physics.Select(d => d.NodeType).ToList();
            Assert.That(physicsTypes, Does.Contain(typeof(ActRigidbodyForceNode)));
            Assert.That(physicsTypes, Does.Contain(typeof(ActRigidbody2DForceNode)));
            Assert.That(physics.All(d => d.Category == "物理"), Is.True);
            Assert.That(physics.All(d => d.PlayModeOnly), Is.True);
            Assert.That(physics.All(d => d.PlayModePreviewMarker == "需 Play 模式预览"), Is.True);

            var only2D = ActNodeRegistry.Search("物理", "2D").Select(d => d.NodeType).ToList();
            Assert.That(only2D, Does.Contain(typeof(ActRigidbody2DForceNode)));
            Assert.That(only2D.Contains(typeof(ActRigidbodyForceNode)), Is.False,
                "搜索 2D 时不应误列 3D 受力节点。");
        }
    }
}
