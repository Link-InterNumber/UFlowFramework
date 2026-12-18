using System;
using System.Collections.Generic;
using UnityEngine;

namespace PowerCellStudio
{
    public sealed class NotifyManager : SingletonBase<NotifyManager>, IModule
    {
        private readonly NotifyGraph _graph = new NotifyGraph();
        private bool _initialized;

        public void OnInit()
        {
            if (_initialized) return;
            _initialized = true;
            BindNodes();
        }

        /// <summary>
        /// Sets up a notification group based on the specified enum type.
        /// 设置一个通知分组，基于指定的枚举类型。
        /// </summary>
        /// <typeparam name="T"></typeparam>
        public void SetNotifyGroup<T>() where T : Enum
        {
            OnInit();
            _graph.SetNotifyGroup<T>();
        }

        public void SetNotifyGroupByType(Type enumType)
        {
            OnInit();
            _graph.SetNotifyGroupByType(enumType);
        }

        /// <summary>
        /// Removes a notification group and clears all its nodes and relationships.
        /// 移除一个通知组
        /// </summary>
        /// <typeparam name="T"></typeparam>
        public void RemoveNotifyGroup<T>() where T :Enum
        {
            _graph.RemoveNotifyGroup<T>();
        }

        /// <summary>
        /// Gets the enum types that have been registered as notification groups.
        /// 获取已经注册为通知分组的枚举类型。
        /// </summary>
        /// <returns>Registered notification group types | 已注册的通知分组类型</returns>
        public IReadOnlyList<Type> GetNotifyGroupTypes()
        {
            return _graph.GetNotifyGroupTypes();
        }

        /// <summary>
        /// Gets the number of nodes in a notification group.
        /// 获取通知分组中的节点数量。
        /// </summary>
        public int GetNotifyGroupCount(Type enumType)
        {
            return _graph.GetNotifyGroupCount(enumType);
        }

        /// <summary>
        /// Gets node state and hierarchy information by enum type and translated index.
        /// 根据枚举类型和转换后的索引获取节点状态及层级信息。
        /// </summary>
        public bool TryGetNotifyNodeInfo(Type enumType, int notifyIndex, out bool isOn, out int notifyNumber,
            out int notifyValue, out int parentIndex, out IReadOnlyCollection<int> children)
        {
            return _graph.TryGetNotifyNodeInfo(enumType, notifyIndex, out isOn, out notifyNumber, out notifyValue, out parentIndex, out children);
        }

        /// <summary>
        /// Gets the notification information of the specified node.
        /// 获取指定节点的通知信息。
        /// </summary>
        /// <param name="type">Notification type | 通知类型</param>
        /// <param name="isOn">Whether the notification is active | 是否激活</param>
        /// <param name="notifyNumber">Number of active notifications | 通知数量</param>
        /// <param name="notifyValue">Notification value | 通知值</param>
        public void GetNotifyInfo<T>(T type, out bool isOn, out int notifyNumber, out int notifyValue) where T : Enum
        {
            _graph.GetNotifyInfo(type, out isOn, out notifyNumber, out notifyValue);
        }

        internal void GetNotifyInfo(Type enumType, int notifyIndex, out bool isOn, out int notifyNumber,
            out int notifyValue)
        {
            _graph.GetNotifyInfo(enumType, notifyIndex, out isOn, out notifyNumber, out notifyValue);
        }

        /// <summary>
        /// Sets the parent-child relationship between notification nodes.
        /// 设置通知节点的父子关系。
        /// </summary>
        /// <param name="child">Child node type | 子节点类型</param>
        /// <param name="parent">Parent node type | 父节点类型</param>
        public void SetNodeParent<T>(T child, T parent) where T : Enum
        {
            _graph.SetNodeParent(child, parent);
        }

        /// <summary>
        /// Removes the parent-child relationship between notification nodes.
        /// 移除通知节点的父子关系。
        /// </summary>
        /// <param name="child"></param>
        /// <typeparam name="T"></typeparam>
        public void RemoveNodeParent<T>(T child) where T : Enum
        {
            _graph.RemoveNodeParent(child);
        }

        /// <summary>
        /// Sets the parent-child relationship between notification nodes across groups.
        /// 设置节点的父节点
        /// </summary>
        /// <param name="child"></param>
        /// <param name="parent"></param>
        /// <typeparam name="T"></typeparam>
        /// <typeparam name="K"></typeparam>
        public void SetNodeParentCrossGroup<T, K>(T child, K parent)
            where T : Enum
            where K : Enum
        {
            _graph.SetNodeParentCrossGroup(child, parent);
        }

        /// <summary>
        /// Removes the parent-child relationship between notification nodes across groups.
        /// 移除节点的父节点
        /// </summary>
        /// <param name="child"></param>
        /// <typeparam name="T"></typeparam>
        public void RemoveNodeParentCrossGroup<T>(T child)
            where T : Enum
        {
            _graph.RemoveNodeParentCrossGroup(child);
        }

        /// <summary>
        /// Recalculates the notification state of the specified node.
        /// 重新计算指定节点的通知状态。
        /// </summary>
        /// <param name="nodeType">Node type | 节点类型</param>
        public void ReCalNodeNotify<T>(T nodeType) where T : Enum
        {
            _graph.ReCalNodeNotify(nodeType);
        }

        /// <summary>
        /// Clears the node state and recalculates through the tree structure upward.
        /// 清空节点状态，并通过树结构向上计算节点状态。
        /// </summary>
        /// <param name="nodeType">Node type | 节点类型</param>
        public void ClearNodeNotify<T>(T nodeType) where T : Enum
        {
            _graph.ClearNodeNotify(nodeType);
        }

        /// <summary>
        /// Clears all notification states and relationships.
        /// 清除所有通知状态和关系。
        /// </summary>
        public void ClearAll()
        {
            _graph.ClearAll();
        }

        /// <summary>
        /// Sets the notification state of a node.
        /// 设置通知节点的状态。
        /// </summary>
        /// <param name="nodeType">Node type | 节点类型</param>
        /// <param name="isOn">Whether to activate the notification | 是否激活通知</param>
        /// <param name="notifyValue">Notification value | 通知值</param>
        public void SetNotify<T>(T nodeType, bool isOn, int notifyValue = 0) where T : Enum
        {
            _graph.SetNotify(nodeType, isOn, notifyValue);
        }

        /// <summary>
        /// Forces a node's notification state to change.
        /// 强制更改节点的通知状态。
        /// </summary>
        /// <param name="nodeType">Node type | 节点类型</param>
        /// <param name="isOn">Whether to activate the notification | 是否激活通知</param>
        /// <param name="notifyValue">Notification value | 通知值</param>
        public void ForceNotify<T>(T nodeType, bool isOn, int notifyValue = 0) where T : Enum
        {
            _graph.ForceNotify(nodeType, isOn, notifyValue);
        }

        /// <summary>
        /// Registers a notification callback.
        /// 注册通知回调。
        /// </summary>
        /// <param name="nodeType">Node type | 节点类型</param>
        /// <param name="fun">Callback function | 回调函数</param>
        public void Register<T>(T nodeType, OnNotifyChange fun) where T : Enum
        {
            OnInit();
            _graph.Register(nodeType, fun);
        }

        internal void Register(Type enumType, int nodeTypeIndex, OnNotifyChange fun)
        {
            OnInit();
            _graph.Register(enumType, nodeTypeIndex, fun);
        }

        /// <summary>
        /// Unregisters a notification callback.
        /// 注销通知回调。
        /// </summary>
        /// <param name="nodeType">Node type | 节点类型</param>
        /// <param name="fun">Callback function | 回调函数</param>
        public void UnRegister<T>(T nodeType, OnNotifyChange fun) where T : Enum
        {
            _graph.UnRegister(nodeType, fun);
        }

        internal void UnRegister(Type enumType, int nodeTypeIndex, OnNotifyChange fun)
        {
            _graph.UnRegister(enumType, nodeTypeIndex, fun);
        }

        /// <summary>
        /// Checks if a notification node is active.
        /// 检查通知节点是否激活。
        /// </summary>
        /// <param name="nodeType">Node type | 节点类型</param>
        /// <param name="notifyNum">Number of active notifications | 通知数量</param>
        /// <returns>Whether the notification is active | 是否激活</returns>
        public bool IsNotifyOn<T>(T nodeType, out int notifyNum) where T : Enum
        {
            return _graph.IsNotifyOn(nodeType, out notifyNum);
        }

        /// <summary>
        /// Gets all child nodes of the specified node.
        /// 获取指定节点的所有子节点。
        /// </summary>
        /// <param name="notifyType">Node type | 节点类型</param>
        /// <param name="isOnOnly">Only return active child nodes | 是否只返回激活的子节点</param>
        /// <returns>Collection of child nodes | 子节点集合</returns>
        public IEnumerable<T> GetChildren<T>(T notifyType, bool isOnOnly = false) where T : Enum
        {
            return _graph.GetChildren(notifyType, isOnOnly);
        }

        /// <summary>
        /// Gets the parent node of the specified node.
        /// 获取指定节点的父节点。
        /// </summary>
        /// <param name="notifyType">Node type | 节点类型</param>
        /// <returns>Parent node type | 父节点类型</returns>
        public T GetParent<T>(T notifyType) where T : Enum
        {
            return _graph.GetParent(notifyType);
        }

        public static void AddNotifer<T>(RectTransform uiNode, T notifyType)  where T : Enum
        {
            if (uiNode == null) return;
            var notifer = uiNode.GetComponentInChildren<Notifier>(true);
            if (notifer)
            {
                var enumType = typeof(T);
                if (notifer.notifyType == enumType)
                    return;

                notifer.Init(notifyType);
            }
            else
            {
                PoolManager.instance.GetGameObjectAsync("Assets/Res/UI/Common/RedPoint.prefab", o =>
                {
                    var notifier = o.GetComponent<Notifier>();
                    if (notifier)
                    {
                        notifier.Init(notifyType);
                    }
                }, PoolManager.PoolGroupName.UI);
            }
        }

        private void BindNodes()
        {
            var allPresets =  ReflectionUtils.GetInstantiableSubtypeInstance<INotifyBindPreset>();
            if (allPresets == null || allPresets.Count == 0) return;
            for (var i = 0; i < allPresets.Count; i++)
            {
                var preset = allPresets[i];
                preset.BindNodes(this);
            }
        }
    }
}
