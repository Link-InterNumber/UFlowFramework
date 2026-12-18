using System;
using System.Collections.Generic;
using UnityEngine;

namespace PowerCellStudio
{
    /// <summary>
    /// 窗口异步加载与排队调度器，统一管理普通窗口与虚拟窗口的加载、预加载与实例化挂载。
    /// <para>Deep window loader managing sequential queuing, preloading, deduplication, and instantiation for UI windows and virtual windows.</para>
    /// </summary>
    public sealed class WindowLoader
    {
        private sealed class PendingWindow
        {
            public Type WindowType;
            public bool IsPreload;
            public object Data;
            public Action BeforeOpen;
            public AssetLoadStatus LoadStatus;
            public string PrefabPath;
            public bool IgnoreRaycast;
            public bool StandaloneCanvas;
            public Type BindWindowType;
        }

        private readonly IUIParent _parent;
        private readonly Func<IAssetLoader> _assetLoaderProvider;
        private readonly Func<RenderMode> _renderModeProvider;
        private readonly Action<Action> _deferAction;
        private readonly List<PendingWindow> _pending = new List<PendingWindow>();
        private bool _isCleared;

        public int PendingCount => _pending.Count;

        public WindowLoader(
            IUIParent parent,
            Func<IAssetLoader> assetLoaderProvider,
            Func<RenderMode> renderModeProvider,
            Action<Action> deferAction)
        {
            _parent = parent ?? throw new ArgumentNullException(nameof(parent));
            _assetLoaderProvider = assetLoaderProvider ?? throw new ArgumentNullException(nameof(assetLoaderProvider));
            _renderModeProvider = renderModeProvider ?? throw new ArgumentNullException(nameof(renderModeProvider));
            _deferAction = deferAction ?? throw new ArgumentNullException(nameof(deferAction));
        }

        public bool IsPending<T>() where T : class, IUIChild
        {
            return IsPending(typeof(T));
        }

        public bool IsPending(Type windowType)
        {
            if (windowType == null) return false;
            for (var i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].WindowType == windowType)
                    return true;
            }
            return false;
        }

        public void Open<T>(object data, Action beforeOpen = null) where T : class, IUIChild
        {
            var windowType = typeof(T);
            if (TryGetPending(windowType, out var existing))
            {
                existing.Data = data;
                existing.BeforeOpen = beforeOpen;
                existing.IsPreload = false;
                return;
            }

            var cached = _parent.GetUI<T>();
            if (cached != null)
            {
                beforeOpen?.Invoke();
                UIUtils.OpenUI(cached, data);
                return;
            }

            Enqueue(windowType, isPreload: false, data, beforeOpen);
        }

        public void Preload<T>() where T : class, IUIChild
        {
            var windowType = typeof(T);
            if (TryGetPending(windowType, out _)) return;
            if (_parent.GetUI<T>() != null) return;

            Enqueue(windowType, isPreload: true, data: null, beforeOpen: null);
        }

        public void Clear()
        {
            _isCleared = true;
            _pending.Clear();
        }

        private void Enqueue(Type windowType, bool isPreload, object data, Action beforeOpen)
        {
            _isCleared = false;
            _pending.Add(new PendingWindow
            {
                WindowType = windowType,
                IsPreload = isPreload,
                Data = data,
                BeforeOpen = beforeOpen,
                LoadStatus = AssetLoadStatus.Unload
            });
            PumpQueue();
        }

        private bool TryGetPending(Type windowType, out PendingWindow entry)
        {
            for (var i = 0; i < _pending.Count; i++)
            {
                if (_pending[i].WindowType == windowType)
                {
                    entry = _pending[i];
                    return true;
                }
            }
            entry = null;
            return false;
        }

        private void PumpQueue()
        {
            while (_pending.Count > 0)
            {
                var current = _pending[0];
                if (current.LoadStatus == AssetLoadStatus.Loaded)
                {
                    _pending.RemoveAt(0);
                    continue;
                }
                if (current.LoadStatus == AssetLoadStatus.Loading)
                {
                    break;
                }

                StartLoad(current);
                break;
            }
        }

        private void StartLoad(PendingWindow entry)
        {
            if (!IsParentAlive()) return;

            ResolveWindowInfo(entry);
            entry.LoadStatus = AssetLoadStatus.Loading;

            if (string.IsNullOrEmpty(entry.PrefabPath))
            {
                UILogger.LogError($"{entry.WindowType.Name}没有配置预制体路径");
                entry.LoadStatus = AssetLoadStatus.Loaded;
                PumpQueue();
                return;
            }

            var loader = _assetLoaderProvider();
            if (loader == null)
            {
                UILogger.LogError($"加载【{entry.WindowType.Name}】失败：AssetLoader 为空");
                entry.LoadStatus = AssetLoadStatus.Loaded;
                PumpQueue();
                return;
            }

            loader.AsyncLoadNInstantiate(
                entry.PrefabPath,
                go => OnLoadSuccess(entry, go),
                () => OnLoadFailed(entry));
        }

        private static void ResolveWindowInfo(PendingWindow entry)
        {
            entry.PrefabPath = null;
            entry.IgnoreRaycast = false;
            entry.StandaloneCanvas = false;
            entry.BindWindowType = null;

            WindowInfo info = null;
            if (IsSubclassOfRawGeneric(typeof(UIVirtualWindow<>), entry.WindowType))
            {
                entry.BindWindowType = WindowInfoCache.GetBindWindowType(entry.WindowType);
                if (entry.BindWindowType != null)
                {
                    info = WindowInfoCache.GetInfo(entry.BindWindowType);
                }
            }
            else if (typeof(UIWindow).IsAssignableFrom(entry.WindowType))
            {
                info = WindowInfoCache.GetInfo(entry.WindowType);
            }

            if (info == null) return;
            entry.PrefabPath = info.path;
            entry.IgnoreRaycast = info.ignoreRaycast;
            entry.StandaloneCanvas = info.standaloneCanvas;
        }

        private void OnLoadSuccess(PendingWindow entry, GameObject go)
        {
            entry.LoadStatus = AssetLoadStatus.Loaded;

            if (_isCleared || !IsParentAlive())
            {
                UILogger.LogError($"正在打开【{entry.WindowType.Name}】但【{_parent.GetType().Name}】已经被销毁");
                _deferAction(() => DestroyInstance(go));
                PumpQueue();
                return;
            }

            var ui = CreateWindowInstance(entry, go);
            if (ui == null)
            {
                UILogger.LogError($"{entry.WindowType.Name}实例化失败");
                _deferAction(() => DestroyInstance(go));
                PumpQueue();
                return;
            }

            ui.prefabPath = entry.PrefabPath;
            UIUtils.SetUIChildToParent(ui, _parent);
            UIUtils.InitUI(ui, entry.IgnoreRaycast, entry.StandaloneCanvas, _renderModeProvider());

            if (entry.IsPreload)
            {
                ui.transform.gameObject.SetActive(false);
                PumpQueue();
                return;
            }

            entry.BeforeOpen?.Invoke();
            UIUtils.OpenUI(ui, entry.Data);
            PumpQueue();
        }

        private static IUIChild CreateWindowInstance(PendingWindow entry, GameObject instanceWindow)
        {
            if (entry.BindWindowType != null)
            {
                var windowInstance = instanceWindow.GetComponent(entry.BindWindowType) as UIWindow;
                if (windowInstance == null)
                {
                    UILogger.LogError($"{entry.BindWindowType.Name}没有挂载在预制体上");
                    return null;
                }

                instanceWindow.name = $"{instanceWindow.name}({entry.WindowType.Name})";
                var virtualWindowInstance = Activator.CreateInstance(entry.WindowType);
                if (virtualWindowInstance == null)
                {
                    UILogger.LogError($"无法创建{entry.WindowType.Name}的实例");
                    return null;
                }

                ReflectionUtils.InvokeMethod(virtualWindowInstance, "BindWindow", windowInstance);
                return virtualWindowInstance as IUIChild;
            }

            return instanceWindow.GetComponent(entry.WindowType) as IUIChild;
        }

        private void OnLoadFailed(PendingWindow entry)
        {
            UILogger.LogError($"加载【{entry.WindowType.Name}】失败");
            entry.LoadStatus = AssetLoadStatus.Loaded;
            PumpQueue();
        }

        private bool IsParentAlive()
        {
            if (_parent == null) return false;
            if (_parent is UnityEngine.Object unityObject && !unityObject) return false;
            return _parent.transform != null && _parent.children != null;
        }

        private static void DestroyInstance(GameObject go)
        {
            if (!go) return;
            if (Application.isPlaying)
            {
                GameObject.Destroy(go);
            }
            else
            {
                GameObject.DestroyImmediate(go);
            }
        }

        private static bool IsSubclassOfRawGeneric(Type generic, Type toCheck)
        {
            while (toCheck != null && toCheck != typeof(object))
            {
                if (toCheck.IsGenericType && toCheck.GetGenericTypeDefinition() == generic)
                    return true;
                toCheck = toCheck.BaseType;
            }
            return false;
        }
    }
}
