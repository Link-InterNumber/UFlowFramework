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
    /// 05 属性面板接缝：数值属性节点的自定义绘制器被自动登记；全部字段经 SerializedProperty/PropertyField
    /// （起值、终值、曲线、混合方式、结束行为）可编辑并进入 Undo；组件类型/数值字段选择器可搜索、改组件类型后
    /// 重列字段、手填回退仍可用；AnimationCurve 的曲线编辑器字段存在。
    /// </summary>
    public class ActNumericPropertyInspectorTests
    {
        private ActAsset _asset;
        private GameObject _target;

        [SetUp]
        public void SetUp()
        {
            _asset = ActAsset.CreateNew();
            _target = new GameObject("Act05_InspectorTest_Target");
            _target.AddComponent<ActNumericTestTarget>();
            _target.AddComponent<ActNumericOtherTestTarget>();
            _target.AddComponent<ActNumericDerivedTestTarget>();
            ActNumericTypeCatalog.ClearCaches();
            ActNumericFieldResolver.ClearCaches();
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

            ActNodeInspectorRegistry.Clear();
            ActNumericTypeCatalog.ClearCaches();
            ActNumericFieldResolver.ClearCaches();
        }

        private ActNumericPropertyNode AddNode(ActNumericPropertyNode node = null)
        {
            var created = node ?? new ActNumericPropertyNode { id = "numeric-node" };
            _asset.tracks[0].nodes.Add(created);
            return created;
        }

        private static SerializedObject CreateSerialized(ActAsset asset)
        {
            var serialized = new SerializedObject(asset);
            serialized.Update();
            return serialized;
        }

        private static ActNumericPropertyEditor CreateEditor(ActAsset asset, out SerializedObject serialized)
        {
            serialized = CreateSerialized(asset);
            var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
            Assert.That(nodeProperty, Is.Not.Null);
            var node = (ActNumericPropertyNode)asset.tracks[0].nodes[0];
            var context = new ActNodeInspectorContext(serialized, nodeProperty, node, ActNodeRegistry.Find(typeof(ActNumericPropertyNode)));
            var inspector = ActNodeInspectorRegistry.Resolve(typeof(ActNumericPropertyNode));
            Assert.That(inspector, Is.Not.Null, "内置数值属性节点必须有自定义属性面板。");
            Assert.That(inspector, Is.TypeOf<ActNumericPropertyInspector>());
            var editor = ((ActNumericPropertyInspector)inspector).CreateEditor(context);
            Assert.That(editor, Is.Not.Null);
            Assert.That(editor.Root.name, Is.EqualTo("ActNumericInspector"));
            return editor;
        }

        // ---------------------------------------------------------------- 绘制器与字段

        [Test]
        public void Inspector_IsAutoRegisteredForBuiltInNumericNode_AndExposesAllFields()
        {
            Assert.That(ActNodeInspectorRegistry.Resolve(typeof(ActNumericPropertyNode)), Is.TypeOf<ActNumericPropertyInspector>());
            Assert.That(ActNodeInspectorRegistry.Unregister(typeof(ActNumericPropertyNode)), Is.False,
                "Built-in inspector is not an explicit registration and cannot be removed by Unregister.");

            AddNode();
            var editor = CreateEditor(_asset, out var serialized);
            using (serialized)
            {
                var root = editor.Root;
                Assert.That(root.Q<TextField>("ActNumericComponentSearch"), Is.Not.Null);
                Assert.That(root.Q<ScrollView>("ActNumericComponentList"), Is.Not.Null);
                Assert.That(root.Q<TextField>("ActNumericFieldSearch"), Is.Not.Null);
                Assert.That(root.Q<ScrollView>("ActNumericFieldList"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActNumericComponentRawField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActNumericFieldRawField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActNumericDeclaringTypeRawField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActNumericFromField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActNumericToField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActNumericCurveField"), Is.Not.Null, "AnimationCurve uses a PropertyField (Unity curve editor).");
                Assert.That(root.Q<PropertyField>("ActNumericBlendField"), Is.Not.Null);
                Assert.That(root.Q<PropertyField>("ActNumericEndField"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActNumericBindingInfo"), Is.Not.Null);
                Assert.That(root.Q<Label>("ActNumericHint"), Is.Not.Null);
            }
        }

        [Test]
        public void Inspector_AllFieldsAreEditableThroughSerializedProperties_AndUndoable()
        {
            var node = AddNode(new ActNumericPropertyNode { id = "edit-all" });
            var editor = CreateEditor(_asset, out var serialized);
            using (serialized)
            {
                // Raw / numeric / enum / curve fields exist on the serialized node and are bound to PropertyFields.
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                var fields = new[] { "componentTypeName", "fieldName", "fieldDeclaringTypeName", "fromValue", "toValue", "curve", "blendMode", "endBehavior" };
                foreach (var name in fields)
                {
                    var relative = nodeProperty.FindPropertyRelative(name);
                    Assert.That(relative, Is.Not.Null, "Serialized field must exist for inspector binding: " + name);
                }

                // Edit everything in one Undo group through SerializedProperty (exactly what PropertyField does).
                Undo.IncrementCurrentGroup();
                nodeProperty.FindPropertyRelative("componentTypeName").stringValue = typeof(ActNumericTestTarget).AssemblyQualifiedName;
                nodeProperty.FindPropertyRelative("fieldName").stringValue = "speed";
                nodeProperty.FindPropertyRelative("fieldDeclaringTypeName").stringValue = typeof(ActNumericTestTarget).FullName;
                nodeProperty.FindPropertyRelative("fromValue").doubleValue = 3.5;
                nodeProperty.FindPropertyRelative("toValue").doubleValue = 9.25;
                nodeProperty.FindPropertyRelative("blendMode").enumValueIndex = (int)ActNumericBlendMode.Multiply;
                nodeProperty.FindPropertyRelative("endBehavior").enumValueIndex = (int)ActNumericEndBehavior.Keep;
                var curve = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 1.5f), new Keyframe(1f, 1f));
                nodeProperty.FindPropertyRelative("curve").animationCurveValue = curve;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                Assert.That(EditorUtility.IsDirty(_asset), Is.True, "Field edits mark the Act dirty.");

                var edited = (ActNumericPropertyNode)_asset.tracks[0].nodes[0];
                Assert.That(edited.componentTypeName, Is.EqualTo(typeof(ActNumericTestTarget).AssemblyQualifiedName));
                Assert.That(edited.fieldName, Is.EqualTo("speed"));
                Assert.That(edited.fieldDeclaringTypeName, Is.EqualTo(typeof(ActNumericTestTarget).FullName));
                Assert.That(edited.fromValue, Is.EqualTo(3.5));
                Assert.That(edited.toValue, Is.EqualTo(9.25));
                Assert.That(edited.blendMode, Is.EqualTo(ActNumericBlendMode.Multiply));
                Assert.That(edited.endBehavior, Is.EqualTo(ActNumericEndBehavior.Keep));
                Assert.That(edited.curve.length, Is.EqualTo(3));
                Assert.That(edited.curve.Evaluate(0.5f), Is.EqualTo(1.5f).Within(1e-4f));

                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                var restored = (ActNumericPropertyNode)_asset.tracks[0].nodes[0];
                Assert.That(restored.componentTypeName, Is.EqualTo(string.Empty));
                Assert.That(restored.fieldName, Is.EqualTo(string.Empty));
                Assert.That(restored.fromValue, Is.EqualTo(0.0));
                Assert.That(restored.toValue, Is.EqualTo(1.0));
                Assert.That(restored.blendMode, Is.EqualTo(ActNumericBlendMode.Override));
                Assert.That(restored.endBehavior, Is.EqualTo(ActNumericEndBehavior.Restore));
                Assert.That(restored.curve.length, Is.EqualTo(2));

                Undo.PerformRedo();
                var redone = (ActNumericPropertyNode)_asset.tracks[0].nodes[0];
                Assert.That(redone.fromValue, Is.EqualTo(3.5));
                Assert.That(redone.toValue, Is.EqualTo(9.25));
                Assert.That(redone.blendMode, Is.EqualTo(ActNumericBlendMode.Multiply));
                Assert.That(redone.endBehavior, Is.EqualTo(ActNumericEndBehavior.Keep));
                Assert.That(redone.curve.length, Is.EqualTo(3));
                Assert.That(redone.blendMode, Is.EqualTo(ActNumericBlendMode.Multiply));
            }

            // The node data itself changed through the serialized path (not a detached copy).
            Assert.That(node.fromValue, Is.EqualTo(3.5));
        }

        // ---------------------------------------------------------------- 组件类型 / 字段目录

        [Test]
        public void Catalog_ListsLoadedComponentSubclasses_AndOnlyValidNumericFields()
        {
            var types = ActNumericTypeCatalog.GetComponentTypes();
            Assert.That(types.Contains(typeof(ActNumericTestTarget)), Is.True, "Loaded project Component subclasses must be listed.");
            Assert.That(types.Contains(typeof(Transform)), Is.True);
            Assert.That(types.Contains(typeof(ActNumericAbstractTestComponent)), Is.False, "Abstract component types are not selectable.");
            Assert.That(types.Contains(typeof(Behaviour)), Is.False, "Abstract Unity base components are not selectable.");
            Assert.That(types.Contains(typeof(MonoBehaviour)), Is.False, "Abstract Unity base components are not selectable.");
            Assert.That(types.All(t => typeof(Component).IsAssignableFrom(t) && !t.IsAbstract), Is.True);

            var fields = ActNumericTypeCatalog.GetNumericFields(typeof(ActNumericTestTarget));
            var names = fields.Select(f => f.Name).ToList();
            Assert.That(names, Is.EquivalentTo(new[] { "speed", "count", "ratio", "_hidden", "_hiddenDouble", "inheritedPublic", "_inheritedInt" }),
                "Catalog lists float/int/double public/[SerializeField] instance fields including inherited ones, and nothing else.");
            Assert.That(names, Does.Not.Contain("StaticValue"));
            Assert.That(names, Does.Not.Contain("ReadonlyValue"));
            Assert.That(names, Does.Not.Contain("ConstValue"));
            Assert.That(names, Does.Not.Contain("label"));
            Assert.That(names, Does.Not.Contain("flag"));
            Assert.That(names, Does.Not.Contain("vector"));
            Assert.That(names, Does.Not.Contain("PropertyValue"));
            Assert.That(names, Does.Not.Contain("_privateUnserialized"));

            var speed = fields.Single(f => f.Name == "speed");
            Assert.That(speed.DeclaringType, Is.EqualTo(typeof(ActNumericTestTarget)));
            Assert.That(speed.DeclaringTypeName, Is.EqualTo(typeof(ActNumericTestTarget).FullName));
            Assert.That(speed.TypeName, Is.EqualTo("Single"));
            var inherited = fields.Single(f => f.Name == "_inheritedInt");
            Assert.That(inherited.DeclaringType, Is.EqualTo(typeof(ActNumericTestBase)));
            Assert.That(inherited.TypeName, Is.EqualTo("Int32"));
            Assert.That(fields.Single(f => f.Name == "ratio").TypeName, Is.EqualTo("Double"));
            Assert.That(speed.DisplayLabel, Does.Contain("speed").And.Contain("ActNumericTestTarget"));
        }

        [Test]
        public void Picker_SearchIsCaseInsensitive_AndFiltersComponentTypesAndFields()
        {
            var hits = ActNumericTypeCatalog.SearchComponentTypes("numerictesttarget");
            Assert.That(hits.Contains(typeof(ActNumericTestTarget)), Is.True);
            Assert.That(hits.Contains(typeof(Transform)), Is.False);

            var full = ActNumericTypeCatalog.SearchComponentTypes("UnityEngine.Transform");
            Assert.That(full, Does.Contain(typeof(Transform)));
            Assert.That(ActNumericTypeCatalog.SearchComponentTypes("  ").Count, Is.EqualTo(ActNumericTypeCatalog.GetComponentTypes().Count));
            Assert.That(ActNumericTypeCatalog.SearchComponentTypes("zzzz-no-such-component-type"), Is.Empty);

            var fieldHits = ActNumericTypeCatalog.SearchFields(typeof(ActNumericTestTarget), "HIDDEN");
            Assert.That(fieldHits.Select(f => f.Name), Is.EquivalentTo(new[] { "_hidden", "_hiddenDouble" }));
            Assert.That(ActNumericTypeCatalog.SearchFields(typeof(ActNumericTestTarget), "inherited"), Is.Not.Empty);
            Assert.That(ActNumericTypeCatalog.SearchFields(typeof(ActNumericTestTarget), "zzzz"), Is.Empty);
            Assert.That(ActNumericTypeCatalog.SearchFields(null, "speed"), Is.Empty);
            Assert.That(ActNumericTypeCatalog.GetNumericFields(null), Is.Empty);
        }

        // ---------------------------------------------------------------- 选择器行为

        [Test]
        public void Picker_EditingComponentType_ReListsFields_AndWritesBindingsWithUndo()
        {
            var node = AddNode(new ActNumericPropertyNode { id = "picked" });
            var editor = CreateEditor(_asset, out var serialized);
            using (serialized)
            {
                // Initially no component type → no fields listed.
                Assert.That(editor.VisibleComponentTypes, Is.Not.Empty);
                Assert.That(editor.VisibleFields, Is.Empty);

                // Search component types.
                editor.SetComponentSearch("numerictest");
                Assert.That(editor.VisibleComponentTypes.Contains(typeof(ActNumericTestTarget)), Is.True);
                Assert.That(editor.VisibleComponentTypes.Contains(typeof(Transform)), Is.False);

                // Pick component type: writes AssemblyQualifiedName, lists that type's numeric fields.
                var componentOption = editor.Root.Q<Button>("ActNumericComponentOption_" + typeof(ActNumericTestTarget).FullName);
                Assert.That(componentOption, Is.Not.Null, "Filtered component option button must exist in the component picker.");
                Assert.That(editor.VisibleComponentTypes.Contains(typeof(ActNumericTestTarget)), Is.True);

                Undo.IncrementCurrentGroup();
                Assert.That(editor.SelectComponentType(typeof(ActNumericTestTarget)), Is.True);
                Assert.That(node.componentTypeName, Is.EqualTo(typeof(ActNumericTestTarget).AssemblyQualifiedName));
                Assert.That(node.fieldName, Is.EqualTo(string.Empty), "No prior field → nothing to keep.");
                Assert.That(editor.VisibleFields.Select(f => f.Name),
                    Is.EquivalentTo(new[] { "speed", "count", "ratio", "_hidden", "_hiddenDouble", "inheritedPublic", "_inheritedInt" }),
                    "Changing component type re-lists the numeric fields of the new type.");

                // Search fields and pick a private [SerializeField] field.
                editor.SetFieldSearch("hidden");
                Assert.That(editor.VisibleFields.Select(f => f.Name), Is.EquivalentTo(new[] { "_hidden", "_hiddenDouble" }));
                var fieldOption = editor.Root.Q<Button>(
                    "ActNumericFieldOption_" + typeof(ActNumericTestTarget).FullName + "._hiddenDouble");
                Assert.That(fieldOption, Is.Not.Null);
                Assert.That(editor.SelectField("_hiddenDouble"), Is.True);
                Assert.That(node.fieldName, Is.EqualTo("_hiddenDouble"));
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(typeof(ActNumericTestTarget).FullName),
                    "Picking a field records its canonical declaring type.");
                Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty,
                    "A binding picked from the selector validates cleanly against the target.");

                // Undo restores the previous binding; redo re-applies it.
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(node.fieldName, Is.EqualTo(string.Empty));
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(string.Empty));
                Undo.PerformUndo();
                Assert.That(node.componentTypeName, Is.EqualTo(string.Empty));
                Undo.PerformRedo();
                Undo.PerformRedo();
                Assert.That(node.componentTypeName, Is.EqualTo(typeof(ActNumericTestTarget).AssemblyQualifiedName));
                Assert.That(node.fieldName, Is.EqualTo("_hiddenDouble"));
            }
        }

        [Test]
        public void Picker_ChangingComponentType_KeepsCompatibleField_OrClearsIncompatibleOne_AndRelists()
        {
            var node = AddNode(new ActNumericPropertyNode
            {
                id = "keep-or-clear",
                componentTypeName = typeof(ActNumericTestTarget).AssemblyQualifiedName,
                fieldName = "_hidden",
                fieldDeclaringTypeName = typeof(ActNumericTestTarget).FullName
            });
            var editor = CreateEditor(_asset, out var serialized);
            using (serialized)
            {
                Assert.That(editor.VisibleFields.Select(f => f.Name), Does.Contain("_hidden"));
                Assert.That(editor.VisibleFields.Select(f => f.Name), Does.Not.Contain("intensity"),
                    "Fields are those of the current component type only.");

                // Switch to another component type: _hidden does not exist there → field + declaring type cleared, list re-populated.
                Assert.That(editor.SelectComponentType(typeof(ActNumericOtherTestTarget)), Is.True);
                Assert.That(node.componentTypeName, Is.EqualTo(typeof(ActNumericOtherTestTarget).AssemblyQualifiedName));
                Assert.That(node.fieldName, Is.EqualTo(string.Empty));
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(string.Empty));
                Assert.That(editor.VisibleFields.Select(f => f.Name), Is.EquivalentTo(new[] { "otherInt", "otherFloat", "_otherHiddenDouble" }));
                Assert.That(editor.VisibleFields.Select(f => f.Name), Does.Contain("_otherHiddenDouble"));
                Assert.That(editor.VisibleFields.Select(f => f.Name), Does.Not.Contain("speed"));

                // Pick a field on the new type; re-selecting the same type is a no-op (no write / Undo).
                Assert.That(editor.SelectField("_otherHiddenDouble"), Is.True);
                Assert.That(node.fieldName, Is.EqualTo("_otherHiddenDouble"));
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(typeof(ActNumericOtherTestTarget).FullName));
                Assert.That(editor.SelectComponentType(typeof(ActNumericOtherTestTarget)), Is.False,
                    "Selecting the same type does not write or create Undo.");

                // Switching to a type without that field clears it again.
                Assert.That(editor.SelectComponentType(typeof(ActNumericTestTarget)), Is.True);
                Assert.That(node.fieldName, Is.EqualTo(string.Empty), "_otherHiddenDouble does not exist on ActNumericTestTarget.");

                // Field search is applied when relisting.
                editor.SetFieldSearch("speed");
                Assert.That(editor.VisibleFields.Select(f => f.Name), Is.EquivalentTo(new[] { "speed" }));
            }
        }

        [Test]
        public void Picker_SwitchingComponentType_RetainsCompatibleField_AndClearsIncompatibleOne()
        {
            var node = AddNode(new ActNumericPropertyNode
            {
                id = "compatible",
                componentTypeName = typeof(ActNumericDerivedTestTarget).AssemblyQualifiedName,
                fieldName = "otherFloat",
                fieldDeclaringTypeName = typeof(ActNumericOtherTestTarget).FullName
            });
            var editor = CreateEditor(_asset, out var serialized);
            using (serialized)
            {
                Assert.That(editor.VisibleFields.Select(f => f.Name), Is.EquivalentTo(new[] { "otherInt", "otherFloat", "_otherHiddenDouble", "extra" }));
                Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty);

                // Base type also has otherFloat (declared on it) → the binding stays valid and is retained.
                Assert.That(editor.SelectComponentType(typeof(ActNumericOtherTestTarget)), Is.True);
                Assert.That(node.componentTypeName, Is.EqualTo(typeof(ActNumericOtherTestTarget).AssemblyQualifiedName));
                Assert.That(node.fieldName, Is.EqualTo("otherFloat"), "A field still valid on the new component type is retained.");
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(typeof(ActNumericOtherTestTarget).FullName));
                Assert.That(editor.VisibleFields.Select(f => f.Name), Is.EquivalentTo(new[] { "otherInt", "otherFloat", "_otherHiddenDouble" }));
                Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty);

                // Switch back to the derived type: compatible `otherFloat` is retained and the derived-only field appears.
                Assert.That(editor.SelectComponentType(typeof(ActNumericDerivedTestTarget)), Is.True);
                Assert.That(node.fieldName, Is.EqualTo("otherFloat"));
                Assert.That(editor.VisibleFields.Select(f => f.Name), Does.Contain("extra"));

                // Derived-only field `extra` is cleared when switching to the base type that lacks it.
                Assert.That(editor.SelectField("extra"), Is.True);
                Assert.That(node.fieldName, Is.EqualTo("extra"));
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(typeof(ActNumericDerivedTestTarget).FullName));
                Assert.That(editor.SelectComponentType(typeof(ActNumericOtherTestTarget)), Is.True);
                Assert.That(node.fieldName, Is.EqualTo(string.Empty));
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(string.Empty));
            }
        }

        [Test]
        public void ManualFallback_HandTypedFieldName_ResolvesAndBadName_FailsValidationWithLocatedError()
        {
            var node = AddNode(new ActNumericPropertyNode
            {
                id = "manual",
                componentTypeName = typeof(ActNumericTestTarget).AssemblyQualifiedName,
                fieldName = "noSuchField"
            });
            var editor = CreateEditor(_asset, out var serialized);
            using (serialized)
            {
                // The raw fallback PropertyFields exist for hand typing (no picker click needed).
                Assert.That(editor.Root.Q<PropertyField>("ActNumericComponentRawField"), Is.Not.Null);
                Assert.That(editor.Root.Q<PropertyField>("ActNumericFieldRawField"), Is.Not.Null);
                Assert.That(editor.Root.Q<PropertyField>("ActNumericDeclaringTypeRawField"), Is.Not.Null);

                // Bad hand-typed name → validation Error with nodeId/reason; picker shows no selection.
                var bad = ActValidator.Validate(_asset, _target).Where(p => p.IsError).ToList();
                Assert.That(bad.Any(p => p.NodeId == "manual" && p.Message.Contains("字段") && p.Message.Contains("noSuchField")), Is.True,
                    Describe(bad));

                // Hand-fix the raw field name and clear stale declaring type, then ApplyModifiedProperties (what the field does).
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                nodeProperty.FindPropertyRelative("fieldName").stringValue = "inheritedPublic";
                nodeProperty.FindPropertyRelative("fieldDeclaringTypeName").stringValue = typeof(ActNumericTestBase).FullName;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty,
                    "A hand-typed inherited field name + declaring type validates once fixed.");
                Assert.That(node.fieldName, Is.EqualTo("inheritedPublic"));

                // Hand-typed bad component type is also a located Error.
                node.componentTypeName = "No.Such.ComponentType, NoAssembly";
                var badType = ActValidator.Validate(_asset, _target).Where(p => p.IsError).ToList();
                Assert.That(badType.Any(p => p.NodeId == "manual" && p.Message.Contains("组件类型")), Is.True, Describe(badType));
            }
        }

        [Test]
        public void Picker_RawFieldEdit_ClearsStaleDeclaringType_ThroughSerializedChangeEvent()
        {
            var node = AddNode(new ActNumericPropertyNode
            {
                id = "raw-event",
                componentTypeName = typeof(ActNumericTestTarget).AssemblyQualifiedName,
                fieldName = "speed",
                fieldDeclaringTypeName = typeof(ActNumericTestTarget).FullName
            });
            var editor = CreateEditor(_asset, out var serialized);
            using (serialized)
            {
                var nodeProperty = ActNodeProperties.Find(serialized, 0, 0);
                Undo.IncrementCurrentGroup();
                nodeProperty.FindPropertyRelative("fieldName").stringValue = "inheritedPublic";
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                Assert.That(node.fieldName, Is.EqualTo("inheritedPublic"));
                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(typeof(ActNumericTestTarget).FullName),
                    "Precondition: stale declaring type remains until the inspector reacts to the change event.");

                // Simulate PropertyField's SerializedPropertyChangeEvent bubbling to the inspector scroll:
                // the raw-field handler clears the stale declaring type and re-lists/resolves.
                using (var evt = SerializedPropertyChangeEvent.GetPooled(nodeProperty))
                {
                    evt.target = editor.Root;
                    editor.OnRawSerializedFieldChanged(evt);
                }

                Assert.That(node.fieldDeclaringTypeName, Is.EqualTo(string.Empty),
                    "Hand-typed field name clears the stale declaring type so it resolves by hierarchy walk.");
                Assert.That(ActValidator.Validate(_asset, _target).Where(p => p.IsError), Is.Empty,
                    "Resulting binding is valid.");
                Assert.That(editor.Root.Q<Label>("ActNumericBindingInfo").text, Does.Contain("ActNumericTestTarget.inheritedPublic"));
            }
        }

        private static string Describe(IEnumerable<ActProblem> problems)
        {
            return string.Join(" | ", problems.Select(p => (p.IsError ? "Error" : "Warning") + " T" + p.TrackIndex + " N" +
                                                            p.NodeIndex + " [" + p.NodeId + "]: " + p.Message));
        }
    }
}
