using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 预览轮开始时对目标 GameObject「根」的完整可序列化状态快照，以及轮结束时对它的一次性还原。
    /// 覆盖范围：根自身的激活状态、name/layer/tag/staticEditorFlags、Transform，以及该根上的全部组件
    /// （内置/自定义/Animator 等）的启用状态与可序列化字段；<b>不</b>覆盖子对象、兄弟对象、场景全局设置、
    /// 轮中根外新建的对象或非序列化运行时状态。
    /// </summary>
    /// <remarks>
    /// <para><b>不是克隆：</b>只保存每个组件经 <see cref="EditorJsonUtility.ToJson(UnityEngine.Object, bool)"/> 得到的
    /// 序列化文本与显式 <c>m_Enabled</c>，不创建任何 GameObject/组件副本，也不修改目标本身（捕获只读）。</para>
    /// <para><b>组件增删：</b>还原时先删除「当前根上有、快照里没有」的组件（Transform 除外，包含轮中新增组件与未清理的临时
    /// <c>ActRunner</c> 兜底），再对快照里已不存在的组件按原类型重建并回写字段。重建出来的是新组件实例（原实例 ID/外部
    /// 引用/订阅不保留），这是对象快照的固有限制；缺失脚本（Missing Script）无法重建，只告警跳过。</para>
    /// <para><b>边界：</b>只在轮开始（Capture）与轮结束（Restore）各调用一次，不进入 Tick / 节点 OnTick / 逐帧采样；
    /// 不使用任何 <c>Undo.*</c> API（不产生 Undo 条目、不清 Undo/Redo 历史）；还原后显式
    /// <see cref="EditorSceneManager.MarkSceneDirty"/>，因为序列化字段的回写不会自动标脏。</para>
    /// </remarks>
    internal sealed class ActPreviewRootSnapshot
    {
        private struct ComponentState
        {
            public Component Component;
            public Type Type;
            public string Json;
            public bool HasEnabled;
            public bool Enabled;
            public ObjectRefState[] References;
        }

        // EditorJsonUtility 的 JSON 文本对对象引用（如 Animator.runtimeAnimatorController、Material/Transform 字段）
        // 只写出 instanceID，FromJsonOverwrite 不能可靠解析回原引用；这类字段单独用 SerializedProperty 读回/写回。
        private struct ObjectRefState
        {
            public string Path;
            public UnityEngine.Object Value;
        }

        private readonly GameObject _target;
        private readonly bool _activeSelf;
        private readonly string _name;
        private readonly int _layer;
        private readonly string _tag;
        private readonly StaticEditorFlags _staticFlags;
        private readonly ComponentState[] _components;

        private ActPreviewRootSnapshot(
            GameObject target,
            bool activeSelf,
            string name,
            int layer,
            string tag,
            StaticEditorFlags staticFlags,
            ComponentState[] components)
        {
            _target = target;
            _activeSelf = activeSelf;
            _name = name;
            _layer = layer;
            _tag = tag;
            _staticFlags = staticFlags;
            _components = components;
        }

        /// <summary>目标对象是否仍然存活（未被销毁）。Whether the captured target still exists.</summary>
        public bool IsTargetAlive => _target != null;

        /// <summary>快照记录的根组件数量（不含 Missing Script）。Captured root component count.</summary>
        public int ComponentCount => _components.Length;

        /// <summary>
        /// 捕获目标根的当前可序列化状态。只读：不调用任何 Undo/标脏/保存 API，不改变目标对象。
        /// 临时 <paramref name="exclude"/>（由调用方在挂载前捕获并排除）不会进入快照。
        /// </summary>
        public static ActPreviewRootSnapshot Capture(GameObject target, Component exclude = null)
        {
            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            var all = target.GetComponents<Component>();
            var list = new List<ComponentState>(all.Length);
            var missingScripts = 0;
            for (var i = 0; i < all.Length; i++)
            {
                var component = all[i];
                if (component == null)
                {
                    // Missing Script：无法序列化也无法重建；保留原样，不纳入快照。
                    missingScripts++;
                    continue;
                }

                if (exclude != null && ReferenceEquals(component, exclude))
                {
                    continue;
                }

                string json;
                try
                {
                    json = EditorJsonUtility.ToJson(component, false);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ActPreviewRootSnapshot] 无法序列化组件 " + component.GetType().Name + "：" + exception.Message);
                    continue;
                }

                var hasEnabled = false;
                var enabled = false;
                List<ObjectRefState> references = null;
                try
                {
                    var serialized = new SerializedObject(component);
                    var enabledProperty = serialized.FindProperty("m_Enabled");
                    if (enabledProperty != null && enabledProperty.propertyType == SerializedPropertyType.Boolean)
                    {
                        hasEnabled = true;
                        enabled = enabledProperty.boolValue;
                    }

                    var iterator = serialized.GetIterator();
                    while (iterator.Next(true))
                    {
                        if (iterator.propertyType != SerializedPropertyType.ObjectReference)
                        {
                            continue;
                        }

                        var reference = iterator.objectReferenceValue;
                        if (reference == null)
                        {
                            continue;
                        }

                        if (references == null)
                        {
                            references = new List<ObjectRefState>();
                        }

                        references.Add(new ObjectRefState { Path = iterator.propertyPath, Value = reference });
                    }
                }
                catch (Exception)
                {
                    hasEnabled = false;
                }

                list.Add(new ComponentState
                {
                    Component = component,
                    Type = component.GetType(),
                    Json = json,
                    HasEnabled = hasEnabled,
                    Enabled = enabled,
                    References = references == null ? null : references.ToArray()
                });
            }

            if (missingScripts > 0)
            {
                Debug.LogWarning("[ActPreviewRootSnapshot] 目标根上有 " + missingScripts + " 个 Missing Script，无法纳入快照或重建。");
            }

            string tag;
            try
            {
                tag = target.tag;
            }
            catch (Exception)
            {
                tag = null;
            }

            return new ActPreviewRootSnapshot(
                target,
                target.activeSelf,
                target.name,
                target.layer,
                tag,
                GameObjectUtility.GetStaticEditorFlags(target),
                list.ToArray());
        }

        /// <summary>
        /// 把目标根一次性还原到捕获时的状态。目标已被销毁时安全返回 false（调用方丢弃基线并告警），不抛异常。
        /// 不删除 Transform；不对子对象/其他场景对象做任何写入；不调用 Undo/保存 API。
        /// </summary>
        public bool Restore()
        {
            var target = _target;
            if (target == null)
            {
                Debug.LogWarning("[ActPreviewRootSnapshot] 目标对象已销毁，无法还原本轮基线。");
                return false;
            }

            try
            {
                var expected = new HashSet<Component>();
                for (var i = 0; i < _components.Length; i++)
                {
                    if (_components[i].Component != null)
                    {
                        expected.Add(_components[i].Component);
                    }
                }

                // 1) 删除轮中新增的根组件（以及未被先清理的临时组件兜底）；Transform/RectTransform 永不删除。
                RemoveUnexpectedComponents(target, expected);

                // 2) 快照里的组件：仍存活则回写字段；已被删掉则按原类型重建再回写。
                for (var i = 0; i < _components.Length; i++)
                {
                    var state = _components[i];
                    var component = state.Component;
                    if (component == null || component.gameObject != target)
                    {
                        component = RecreateComponent(target, state.Type);
                        if (component == null)
                        {
                            continue;
                        }

                        _components[i].Component = component;
                        expected.Add(component);
                    }

                    ApplyComponentState(state, component);
                }

                // 3) 重建时 [RequireComponent] 可能自动补挂快照之外的组件：再扫一次，保持「根上只有快照原组件」。
                RemoveUnexpectedComponents(target, expected);

                // 4) 根元数据；SetActive 放最后，避免先启用触发 OnEnable 副作用。
                if (!string.Equals(target.name, _name, StringComparison.Ordinal))
                {
                    target.name = _name;
                }

                if (target.layer != _layer)
                {
                    target.layer = _layer;
                }

                if (!string.IsNullOrEmpty(_tag))
                {
                    try
                    {
                        target.tag = _tag;
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("[ActPreviewRootSnapshot] 无法恢复物体 Tag「" + _tag + "」：" + exception.Message);
                    }
                }

                if (GameObjectUtility.GetStaticEditorFlags(target) != _staticFlags)
                {
                    GameObjectUtility.SetStaticEditorFlags(target, _staticFlags);
                }

                if (target.activeSelf != _activeSelf)
                {
                    target.SetActive(_activeSelf);
                }

                var scene = target.scene;
                if (scene.IsValid() && scene.isLoaded)
                {
                    // Play 域没有编辑器脏标记语义：退出 Play 由 Unity 自行回滚场景，不调用 MarkSceneDirty。
                    if (!Application.isPlaying)
                    {
                        EditorSceneManager.MarkSceneDirty(scene);
                    }
                }

                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewRootSnapshot] 还原目标根基线时发生异常：" + exception.Message);
                return false;
            }
        }

        private static void RemoveUnexpectedComponents(GameObject target, HashSet<Component> expected)
        {
            var current = target.GetComponents<Component>();
            for (var i = 0; i < current.Length; i++)
            {
                var component = current[i];
                if (component == null || component is Transform)
                {
                    continue;
                }

                if (expected.Contains(component))
                {
                    continue;
                }

                try
                {
                    // Play 域用帧末 Destroy（Unity 推荐），EditMode 立即销毁以保持「还原后立刻干净」。
                    if (Application.isPlaying)
                    {
                        UnityEngine.Object.Destroy(component);
                    }
                    else
                    {
                        UnityEngine.Object.DestroyImmediate(component);
                    }
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[ActPreviewRootSnapshot] 无法移除轮中新增的组件 " + component.GetType().Name + "：" + exception.Message);
                }
            }
        }

        private static Component RecreateComponent(GameObject target, Type type)
        {
            if (type == null || typeof(Transform).IsAssignableFrom(type))
            {
                return null;
            }

            try
            {
                return target.AddComponent(type);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewRootSnapshot] 无法重建根组件 " + type.Name + "：" + exception.Message);
                return null;
            }
        }

        private void ApplyComponentState(ComponentState state, Component component)
        {
            if (component == null)
            {
                return;
            }

            try
            {
                if (!string.IsNullOrEmpty(state.Json))
                {
                    EditorJsonUtility.FromJsonOverwrite(state.Json, component);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewRootSnapshot] 回写组件 " + component.GetType().Name + " 字段失败：" + exception.Message);
            }

            var hasReferences = state.References != null && state.References.Length > 0;
            if (!state.HasEnabled && !hasReferences)
            {
                return;
            }

            try
            {
                var serialized = new SerializedObject(component);
                var modified = false;
                if (state.HasEnabled)
                {
                    var enabledProperty = serialized.FindProperty("m_Enabled");
                    if (enabledProperty != null && enabledProperty.propertyType == SerializedPropertyType.Boolean &&
                        enabledProperty.boolValue != state.Enabled)
                    {
                        enabledProperty.boolValue = state.Enabled;
                        modified = true;
                    }
                }

                if (hasReferences)
                {
                    for (var i = 0; i < state.References.Length; i++)
                    {
                        var reference = state.References[i];
                        var property = serialized.FindProperty(reference.Path);
                        if (property == null || property.propertyType != SerializedPropertyType.ObjectReference)
                        {
                            continue;
                        }

                        if (!ReferenceEquals(property.objectReferenceValue, reference.Value))
                        {
                            property.objectReferenceValue = reference.Value;
                            modified = true;
                        }
                    }
                }

                if (modified)
                {
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[ActPreviewRootSnapshot] 恢复组件 " + component.GetType().Name + " 启用状态/对象引用失败：" + exception.Message);
            }
        }
    }
}
