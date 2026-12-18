using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests
{
    public class WindowLoaderTests
    {
        private const string FirstPrefabPath = "ui/test_first_window";
        private const string SecondPrefabPath = "ui/test_second_window";
        private const string HostPrefabPath = "ui/test_host_window";

        private GameObject _parentGo;
        private StubUIParent _parent;
        private StubAssetLoader _assetLoader;
        private readonly List<GameObject> _createdObjects = new List<GameObject>();
        private int _deferCallCount;

        [SetUp]
        public void SetUp()
        {
            _parentGo = new GameObject("TestUIPage", typeof(RectTransform));
            _createdObjects.Add(_parentGo);
            _parent = _parentGo.AddComponent<StubUIParent>();
            _assetLoader = new StubAssetLoader();
            _deferCallCount = 0;
        }

        [TearDown]
        public void TearDown()
        {
            for (var i = _createdObjects.Count - 1; i >= 0; i--)
            {
                var go = _createdObjects[i];
                if (go)
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
            _createdObjects.Clear();
        }

        private WindowLoader CreateLoader(Func<IAssetLoader> loaderProvider = null)
        {
            return new WindowLoader(
                _parent,
                loaderProvider ?? (() => _assetLoader),
                () => RenderMode.ScreenSpaceOverlay,
                action =>
                {
                    _deferCallCount++;
                    action?.Invoke();
                });
        }

        private GameObject CreateWindowPrefabInstance<T>(string name) where T : UIWindow
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(T));
            _createdObjects.Add(go);
            return go;
        }

        private GameObject CreateEmptyPrefabInstance(string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            _createdObjects.Add(go);
            return go;
        }

        [Test]
        public void Open_SequentialDistinctWindows_LoadsAndOpensStrictlyInEnqueueOrder()
        {
            var loader = CreateLoader();
            var events = new List<string>();

            loader.Open<FirstTestWindow>("payload-1", () => events.Add("before-1"));
            loader.Open<SecondTestWindow>("payload-2", () => events.Add("before-2"));

            Assert.That(loader.PendingCount, Is.EqualTo(2));
            Assert.That(loader.IsPending<FirstTestWindow>(), Is.True);
            Assert.That(loader.IsPending<SecondTestWindow>(), Is.True);
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));
            Assert.That(_assetLoader.Requests[0].Address, Is.EqualTo(FirstPrefabPath));

            var firstGo = CreateWindowPrefabInstance<FirstTestWindow>("FirstWindow");
            var firstWindow = firstGo.GetComponent<FirstTestWindow>();
            firstWindow.OnOpenCallback = data => events.Add($"open-1:{data}");

            _assetLoader.CompleteAt(0, firstGo);

            Assert.That(firstWindow.isOpened, Is.True);
            Assert.That(firstWindow.LastData, Is.EqualTo("payload-1"));
            Assert.That(loader.PendingCount, Is.EqualTo(1));
            Assert.That(loader.IsPending<FirstTestWindow>(), Is.False);
            Assert.That(loader.IsPending<SecondTestWindow>(), Is.True);
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(2));
            Assert.That(_assetLoader.Requests[1].Address, Is.EqualTo(SecondPrefabPath));

            var secondGo = CreateWindowPrefabInstance<SecondTestWindow>("SecondWindow");
            var secondWindow = secondGo.GetComponent<SecondTestWindow>();
            secondWindow.OnOpenCallback = data => events.Add($"open-2:{data}");

            _assetLoader.CompleteAt(1, secondGo);

            Assert.That(secondWindow.isOpened, Is.True);
            Assert.That(secondWindow.LastData, Is.EqualTo("payload-2"));
            Assert.That(loader.PendingCount, Is.EqualTo(0));
            Assert.That(events, Is.EqualTo(new[]
            {
                "before-1",
                "open-1:payload-1",
                "before-2",
                "open-2:payload-2"
            }));
        }

        [Test]
        public void Open_DuplicatePendingRequest_DeduplicatesAndUsesLatestPayloadAndCallback()
        {
            var loader = CreateLoader();
            var callbackOrder = new List<string>();

            loader.Open<FirstTestWindow>("stale-data", () => callbackOrder.Add("stale-cb"));
            loader.Open<FirstTestWindow>("latest-data", () => callbackOrder.Add("latest-cb"));

            Assert.That(loader.PendingCount, Is.EqualTo(1));
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));

            var go = CreateWindowPrefabInstance<FirstTestWindow>("FirstWindow");
            var window = go.GetComponent<FirstTestWindow>();
            _assetLoader.CompleteAt(0, go);

            Assert.That(window.isOpened, Is.True);
            Assert.That(window.LastData, Is.EqualTo("latest-data"));
            Assert.That(callbackOrder, Is.EqualTo(new[] { "latest-cb" }));
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void Open_AlreadyCachedWindow_ReopensWithoutLoading()
        {
            var loader = CreateLoader();
            loader.Open<FirstTestWindow>("initial");

            var go = CreateWindowPrefabInstance<FirstTestWindow>("FirstWindow");
            var window = go.GetComponent<FirstTestWindow>();
            _assetLoader.CompleteAt(0, go);

            var beforeOpenCalled = false;
            loader.Open<FirstTestWindow>("reopen", () => beforeOpenCalled = true);

            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));
            Assert.That(beforeOpenCalled, Is.True);
            Assert.That(window.LastData, Is.EqualTo("reopen"));
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void Preload_ThenOpenWhilePending_UpgradesToOpenWithoutSecondLoad()
        {
            var loader = CreateLoader();
            var beforeOpenCalled = false;

            loader.Preload<FirstTestWindow>();
            Assert.That(loader.PendingCount, Is.EqualTo(1));
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));

            loader.Open<FirstTestWindow>("upgraded-payload", () => beforeOpenCalled = true);
            Assert.That(loader.PendingCount, Is.EqualTo(1));
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));

            var go = CreateWindowPrefabInstance<FirstTestWindow>("FirstWindow");
            var window = go.GetComponent<FirstTestWindow>();
            _assetLoader.CompleteAt(0, go);

            Assert.That(beforeOpenCalled, Is.True);
            Assert.That(go.activeSelf, Is.True);
            Assert.That(window.isOpened, Is.True);
            Assert.That(window.LastData, Is.EqualTo("upgraded-payload"));
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void Preload_WithoutUpgrade_InstantiatesInactiveWindow()
        {
            var loader = CreateLoader();
            loader.Preload<FirstTestWindow>();

            var go = CreateWindowPrefabInstance<FirstTestWindow>("FirstWindow");
            var window = go.GetComponent<FirstTestWindow>();
            _assetLoader.CompleteAt(0, go);

            Assert.That(go.activeSelf, Is.False);
            Assert.That(window.isOpened, Is.False);
            Assert.That(_parent.GetUI<FirstTestWindow>(), Is.SameAs(window));
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void Open_VirtualWindow_ResolvesHostPrefabAndBindsInstance()
        {
            var loader = CreateLoader();
            var beforeOpenCalled = false;

            loader.Open<TestVirtualWindow>("virtual-payload", () => beforeOpenCalled = true);

            Assert.That(loader.PendingCount, Is.EqualTo(1));
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));
            Assert.That(_assetLoader.Requests[0].Address, Is.EqualTo(HostPrefabPath));

            var go = CreateWindowPrefabInstance<HostTestWindow>("HostWindow");
            var hostWindow = go.GetComponent<HostTestWindow>();
            _assetLoader.CompleteAt(0, go);

            var virtualWindow = _parent.GetUI<TestVirtualWindow>();
            Assert.That(virtualWindow, Is.Not.Null);
            Assert.That(virtualWindow.BoundWindow, Is.SameAs(hostWindow));
            Assert.That(virtualWindow.isOpened, Is.True);
            Assert.That(virtualWindow.LastData, Is.EqualTo("virtual-payload"));
            Assert.That(beforeOpenCalled, Is.True);
            Assert.That(go.name, Does.Contain("(TestVirtualWindow)"));
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void Open_MissingPrefabPath_LogsErrorAndAdvancesQueue()
        {
            var loader = CreateLoader();
            LogAssert.Expect(LogType.Error, new Regex("没有配置预制体路径"));

            loader.Open<MissingInfoTestWindow>("ignored");
            loader.Open<FirstTestWindow>("next-payload");

            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));
            Assert.That(_assetLoader.Requests[0].Address, Is.EqualTo(FirstPrefabPath));

            var go = CreateWindowPrefabInstance<FirstTestWindow>("FirstWindow");
            _assetLoader.CompleteAt(0, go);

            Assert.That(_parent.GetUI<FirstTestWindow>().isOpened, Is.True);
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void Open_AssetLoadFails_LogsErrorAndAdvancesQueue()
        {
            var loader = CreateLoader();
            loader.Open<FirstTestWindow>("will-fail");
            loader.Open<SecondTestWindow>("will-succeed");

            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));

            LogAssert.Expect(LogType.Error, new Regex("加载【FirstTestWindow】失败"));
            _assetLoader.FailAt(0);

            Assert.That(_parent.GetUI<FirstTestWindow>(), Is.Null);
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(2));
            Assert.That(_assetLoader.Requests[1].Address, Is.EqualTo(SecondPrefabPath));

            var secondGo = CreateWindowPrefabInstance<SecondTestWindow>("SecondWindow");
            _assetLoader.CompleteAt(1, secondGo);

            Assert.That(_parent.GetUI<SecondTestWindow>().isOpened, Is.True);
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void Open_MissingWindowComponentOnPrefab_DestroysInstanceAndAdvancesQueue()
        {
            var loader = CreateLoader();
            loader.Open<FirstTestWindow>("bad-prefab");
            loader.Open<SecondTestWindow>("good-prefab");

            var invalidGo = CreateEmptyPrefabInstance("InvalidPrefab");
            LogAssert.Expect(LogType.Error, new Regex("FirstTestWindow实例化失败"));
            _assetLoader.CompleteAt(0, invalidGo);

            Assert.That(_deferCallCount, Is.EqualTo(1));
            Assert.That(invalidGo == null, Is.True);
            Assert.That(_parent.GetUI<FirstTestWindow>(), Is.Null);
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(2));

            var secondGo = CreateWindowPrefabInstance<SecondTestWindow>("SecondWindow");
            _assetLoader.CompleteAt(1, secondGo);

            Assert.That(_parent.GetUI<SecondTestWindow>().isOpened, Is.True);
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void OnLoadSuccess_DestroyedParentPage_DestroysInstantiatedObjectViaDeferAction()
        {
            var loader = CreateLoader();
            loader.Open<FirstTestWindow>("payload-1");
            loader.Open<SecondTestWindow>("payload-2");

            UnityEngine.Object.DestroyImmediate(_parentGo);

            var go = CreateWindowPrefabInstance<FirstTestWindow>("OrphanWindow");
            LogAssert.Expect(LogType.Error, new Regex("已经被销毁"));
            _assetLoader.CompleteAt(0, go);

            Assert.That(_deferCallCount, Is.EqualTo(1));
            Assert.That(go == null, Is.True);
            Assert.That(_assetLoader.Requests.Count, Is.EqualTo(1));
        }

        [Test]
        public void Clear_WhileLoadInFlight_DestroysInstantiatedObjectOnCompletion()
        {
            var loader = CreateLoader();
            loader.Open<FirstTestWindow>("payload-1");
            loader.Clear();

            var go = CreateWindowPrefabInstance<FirstTestWindow>("ClearedWindow");
            LogAssert.Expect(LogType.Error, new Regex("已经被销毁"));
            _assetLoader.CompleteAt(0, go);

            Assert.That(_deferCallCount, Is.EqualTo(1));
            Assert.That(go == null, Is.True);
            Assert.That(loader.PendingCount, Is.EqualTo(0));
        }

        private sealed class StubUIParent : MonoBehaviour, IUIParent
        {
            private readonly HashStack<IUIChild> _openedUIs = new HashStack<IUIChild>();
            private readonly Dictionary<Type, IUIChild> _children = new Dictionary<Type, IUIChild>();

            public Canvas canvasCom { get; set; }
            HashStack<IUIChild> IUIParent.openedUIs => _openedUIs;
            Dictionary<Type, IUIChild> IUIParent.children => _children;
            public PagePushMode pushMode { get; set; }

            public IAssetLoader assetsLoader => null;
            public RectTransform rectTransform => transform as RectTransform;
            public bool isOpened => true;

            public void OpenUI<T>(object data, Action beforeOpen = null) where T : class, IUIChild { }
            public void PreloadUI<T>() where T : class, IUIChild { }
            public bool CloseUI<T>(Action onClosed = null) where T : class, IUIChild => false;
            bool IUIParent.CloseUI<T>(T uiChild, Action afterClosed) => false;

            public T GetUI<T>() where T : class, IUIChild
            {
                return _children.TryGetValue(typeof(T), out var child) ? child as T : null;
            }

            public T GetOpenedUI<T>() where T : class, IUIChild => null;
            public bool IsUIGoingToOpen<T>() where T : class, IUIChild => false;
            public bool IsUIGoingToOpen(Type windowType) => false;
            public bool IsAnyWindowOpening() => false;
            public IUIChild GetTopUI() => null;

            public void OnUIInstanced() { }
            public void OnUIDestroy() { }
            void IUIComponent.Open(object data) { }
            public void OnOpen(object data) { }
            bool IUIComponent.Close() => true;
            public void OnClose() { }
            public void OnFocus() { }
            public void RegisterEvent() { }
            public void DeregisterEvent() { }
        }

        private sealed class StubAssetLoader : IAssetLoader
        {
            public sealed class LoadRequest
            {
                public string Address;
                public OnLoadSuccess<GameObject> OnSuccess;
                public OnLoadFailed OnFail;
                public bool Completed;
            }

            public readonly List<LoadRequest> Requests = new List<LoadRequest>();

            public int index => 0;
            public bool spawned => true;
            public string tag { get; set; }

            public void Init() { }
            public void Deinit() { }
            public bool Release(string address) => true;
            public bool IsLoading(string address) => false;
            public bool IsAnyLoading() => false;

            public void LoadAsync<T>(string address, OnLoadSuccess<T> onSuccess, OnLoadFailed onFail = null) where T : UnityEngine.Object
            {
                throw new NotSupportedException();
            }

            public Task<T> LoadTask<T>(string address) where T : UnityEngine.Object
            {
                throw new NotSupportedException();
            }

            public LoaderYieldInstruction<T> LoadAsYieldInstruction<T>(string address) where T : UnityEngine.Object
            {
                throw new NotSupportedException();
            }

            public void AsyncLoadNInstantiate(string address, OnLoadSuccess<GameObject> onSuccess, OnLoadFailed onFail = null)
            {
                Requests.Add(new LoadRequest
                {
                    Address = address,
                    OnSuccess = onSuccess,
                    OnFail = onFail
                });
            }

            public void AsyncLoadNInstantiate(string address, Transform parent, OnLoadSuccess<GameObject> onSuccess, OnLoadFailed onFail = null)
            {
                AsyncLoadNInstantiate(address, onSuccess, onFail);
            }

            public void LoadAllAsync<T>(string label, OnLoadSuccess<IList<T>> onSuccess, OnLoadFailed onFail = null) where T : UnityEngine.Object
            {
                throw new NotSupportedException();
            }

            public IEnumerable<string> GetAllLoadedAssets()
            {
                return Array.Empty<string>();
            }

            public void CompleteAt(int requestIndex, GameObject instance)
            {
                var req = Requests[requestIndex];
                req.Completed = true;
                req.OnSuccess?.Invoke(instance);
            }

            public void FailAt(int requestIndex)
            {
                var req = Requests[requestIndex];
                req.Completed = true;
                req.OnFail?.Invoke();
            }
        }

        [WindowInfo(FirstPrefabPath)]
        private sealed class FirstTestWindow : UIWindow
        {
            public object LastData { get; private set; }
            public Action<object> OnOpenCallback;

            public override void OnOpen(object data)
            {
                LastData = data;
                OnOpenCallback?.Invoke(data);
            }

            public override void OnClose() { }
        }

        [WindowInfo(SecondPrefabPath)]
        private sealed class SecondTestWindow : UIWindow
        {
            public object LastData { get; private set; }
            public Action<object> OnOpenCallback;

            public override void OnOpen(object data)
            {
                LastData = data;
                OnOpenCallback?.Invoke(data);
            }

            public override void OnClose() { }
        }

        [WindowInfo(HostPrefabPath)]
        private sealed class HostTestWindow : UIWindow
        {
            public override void OnOpen(object data) { }
            public override void OnClose() { }
        }

        private sealed class TestVirtualWindow : UIVirtualWindow<HostTestWindow>
        {
            public HostTestWindow BoundWindow => window;
            public object LastData { get; private set; }

            public override void OnOpen(object data)
            {
                LastData = data;
            }

            public override void OnClose() { }
            public override void OnFocus() { }
        }

        private sealed class MissingInfoTestWindow : UIWindow
        {
            public override void OnOpen(object data) { }
            public override void OnClose() { }
        }
    }
}
