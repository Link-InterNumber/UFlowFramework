using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace PowerCellStudio.Tests
{
    public class WindowLoaderTests
    {
        private const string TempFolder = "Assets/__WindowLoaderTests__";
        private const string EmptyPrefabPath = TempFolder + "/WindowLoaderEmptyWindow.prefab";
        private const string MissingPrefabPath = TempFolder + "/WindowLoaderMissingWindow.prefab";
        // 虚拟窗口的宿主由绑定的 UIWindow 类型决定：GuidanceWindow 的 WindowInfo 指向这个真实工程预制体。
        private const string HostPrefabPath = "Assets/UFlowFramework/BuiltIn/UI/GuidanceWindow.prefab";

        private static readonly List<string> EventLog = new List<string>();

        private GameObject _parentGo;
        private StubUIParent _parent;
        private IAssetLoader _assetLoader;
        private readonly List<GameObject> _createdObjects = new List<GameObject>();
        private int _deferCallCount;

        [OneTimeSetUp]
        public void WindowLoaderFixtureSetUp()
        {
            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }

            AssetDatabase.CreateFolder("Assets", "__WindowLoaderTests__");
            CreateEmptyPrefab(EmptyPrefabPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        [OneTimeTearDown]
        public void WindowLoaderFixtureTearDown()
        {
            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }

            AssetDatabase.Refresh();
        }

        private static void CreateEmptyPrefab(string path)
        {
            var go = new GameObject("WindowLoaderEmptyWindow", typeof(RectTransform));
            try
            {
                var prefab = PrefabUtility.SaveAsPrefabAsset(go, path);
                Assert.That(prefab, Is.Not.Null, "Temporary empty prefab must be created: " + path);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [SetUp]
        public void SetUp()
        {
            EventLog.Clear();
            _parentGo = new GameObject("TestUIPage", typeof(RectTransform));
            _createdObjects.Add(_parentGo);
            _parent = _parentGo.AddComponent<StubUIParent>();
            _assetLoader = AssetUtils.SpawnLoader();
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
            // 虚拟窗口的 OnUIInstanced 与注入的 _assetLoader 都从 AssetUtils 池领取 loader；测试结束后统一归还。
            AssetUtils.DeSpawnAllLoader();
            _assetLoader = null;
            _parent = null;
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

        [Test]
        public void Open_SequentialDistinctWindows_LoadsAndOpensInCallOrder()
        {
            var loader = CreateLoader();

            loader.Open<FirstTestWindow>("payload-1", () => EventLog.Add("before-1"));
            loader.Open<SecondTestWindow>("payload-2", () => EventLog.Add("before-2"));

            var first = _parent.GetUI<FirstTestWindow>();
            var second = _parent.GetUI<SecondTestWindow>();
            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.Not.Null);
            Assert.That(first.isOpened, Is.True);
            Assert.That(second.isOpened, Is.True);
            Assert.That(first.LastData, Is.EqualTo("payload-1"));
            Assert.That(second.LastData, Is.EqualTo("payload-2"));
            Assert.That(first.BoundWindow, Is.Not.Null);
            Assert.That(second.BoundWindow, Is.Not.Null);
            Assert.That(first.BoundWindow, Is.Not.SameAs(second.BoundWindow));
            Assert.That(loader.PendingCount, Is.Zero);
            Assert.That(EventLog, Is.EqualTo(new[]
            {
                "before-1",
                "open:payload-1",
                "before-2",
                "open:payload-2"
            }));
            Assert.That(_parentGo.transform.childCount, Is.EqualTo(2));
            Assert.That(_assetLoader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { HostPrefabPath }));
        }

        [Test]
        public void Open_AlreadyCachedWindow_ReopensWithoutLoading()
        {
            var loader = CreateLoader();
            loader.Open<FirstTestWindow>("initial");

            var first = _parent.GetUI<FirstTestWindow>();
            Assert.That(first, Is.Not.Null);
            Assert.That(first.isOpened, Is.True);

            var beforeOpenCalled = false;
            loader.Open<FirstTestWindow>("reopen", () => beforeOpenCalled = true);

            Assert.That(beforeOpenCalled, Is.True);
            Assert.That(first.LastData, Is.EqualTo("reopen"));
            Assert.That(loader.PendingCount, Is.Zero);
            Assert.That(_parent.GetUI<FirstTestWindow>(), Is.SameAs(first),
                "A cached (already instantiated) window is reopened, not instantiated again.");
            Assert.That(_parentGo.transform.childCount, Is.EqualTo(1));
            Assert.That(_parentGo.GetComponentsInChildren<GuidanceWindow>(true).Length, Is.EqualTo(1));
        }

        [Test]
        public void Preload_ThenOpen_ReusesPreloadedWindowWithoutSecondLoad()
        {
            var loader = CreateLoader();
            var beforeOpenCalled = false;

            loader.Preload<FirstTestWindow>();
            Assert.That(loader.PendingCount, Is.Zero);
            var preloaded = _parent.GetUI<FirstTestWindow>();
            Assert.That(preloaded, Is.Not.Null);
            Assert.That(preloaded.BoundWindow.gameObject.activeSelf, Is.False);
            Assert.That(preloaded.isOpened, Is.False);
            Assert.That(_assetLoader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { HostPrefabPath }));

            loader.Open<FirstTestWindow>("upgraded-payload", () => beforeOpenCalled = true);

            Assert.That(beforeOpenCalled, Is.True);
            Assert.That(_parent.GetUI<FirstTestWindow>(), Is.SameAs(preloaded));
            Assert.That(preloaded.BoundWindow.gameObject.activeSelf, Is.True);
            Assert.That(preloaded.isOpened, Is.True);
            Assert.That(preloaded.LastData, Is.EqualTo("upgraded-payload"));
            Assert.That(loader.PendingCount, Is.Zero);
            Assert.That(_parentGo.transform.childCount, Is.EqualTo(1),
                "Opening a preloaded window must not instantiate a second copy.");
        }

        [Test]
        public void Preload_WithoutUpgrade_InstantiatesInactiveWindow()
        {
            var loader = CreateLoader();
            loader.Preload<FirstTestWindow>();

            var window = _parent.GetUI<FirstTestWindow>();
            Assert.That(window, Is.Not.Null);
            Assert.That(window.BoundWindow, Is.Not.Null);
            Assert.That(window.BoundWindow.gameObject.activeSelf, Is.False);
            Assert.That(window.isOpened, Is.False);
            Assert.That(loader.PendingCount, Is.Zero);
        }

        [Test]
        public void Open_VirtualWindow_ResolvesHostPrefabAndBindsInstance()
        {
            var loader = CreateLoader();
            var beforeOpenCalled = false;

            loader.Open<TestVirtualWindow>("virtual-payload", () => beforeOpenCalled = true);

            var virtualWindow = _parent.GetUI<TestVirtualWindow>();
            Assert.That(virtualWindow, Is.Not.Null);
            Assert.That(loader.PendingCount, Is.Zero);
            Assert.That(virtualWindow.BoundWindow, Is.Not.Null);
            Assert.That(virtualWindow.isOpened, Is.True);
            Assert.That(virtualWindow.LastData, Is.EqualTo("virtual-payload"));
            Assert.That(beforeOpenCalled, Is.True);
            Assert.That(virtualWindow.BoundWindow.gameObject.name, Does.Contain("(TestVirtualWindow)"));
            Assert.That(_assetLoader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { HostPrefabPath }));
        }

        [Test]
        public void Open_MissingPrefabPath_LogsErrorAndAdvancesQueue()
        {
            var loader = CreateLoader();
            LogAssert.Expect(LogType.Error, new Regex("没有配置预制体路径"));

            loader.Open<MissingInfoTestWindow>("ignored");
            loader.Open<FirstTestWindow>("next-payload");

            Assert.That(_parent.GetUI<MissingInfoTestWindow>(), Is.Null);
            Assert.That(_parent.GetUI<FirstTestWindow>(), Is.Not.Null);
            Assert.That(_parent.GetUI<FirstTestWindow>().isOpened, Is.True);
            Assert.That(loader.PendingCount, Is.Zero);
        }

        [Test]
        public void Open_AssetLoadFails_LogsErrorAndAdvancesQueue()
        {
            var loader = CreateLoader();
            LogAssert.Expect(LogType.Error, new Regex("加载【MissingPrefabWindow】失败"));

            loader.Open<MissingPrefabWindow>("will-fail");
            loader.Open<SecondTestWindow>("will-succeed");

            Assert.That(_parent.GetUI<MissingPrefabWindow>(), Is.Null);
            Assert.That(_parent.GetUI<SecondTestWindow>(), Is.Not.Null);
            Assert.That(_parent.GetUI<SecondTestWindow>().isOpened, Is.True);
            Assert.That(loader.PendingCount, Is.Zero);
            Assert.That(_assetLoader.GetAllLoadedAssets(), Is.EquivalentTo(new[] { HostPrefabPath }));
        }

        [Test]
        public void Open_MissingWindowComponentOnPrefab_DestroysInstanceAndAdvancesQueue()
        {
            var loader = CreateLoader();
            LogAssert.Expect(LogType.Error, new Regex("BadPrefabWindow实例化失败"));

            loader.Open<BadPrefabWindow>("bad-prefab");
            loader.Open<SecondTestWindow>("good-prefab");

            Assert.That(_deferCallCount, Is.EqualTo(1));
            Assert.That(_parent.GetUI<BadPrefabWindow>(), Is.Null);
            Assert.That(_parentGo.transform.childCount, Is.EqualTo(1), "The bad instance is destroyed; only the good window remains.");
            Assert.That(_parent.GetUI<SecondTestWindow>(), Is.Not.Null);
            Assert.That(_parent.GetUI<SecondTestWindow>().isOpened, Is.True);
            Assert.That(loader.PendingCount, Is.Zero);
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

        /// <summary>以 GuidanceWindow 为宿主的虚拟窗口：测试可记录 OnOpen 数据，且不改动 GuidanceWindow 业务字段。</summary>
        private sealed class FirstTestWindow : UIVirtualWindow<GuidanceWindow>
        {
            public GuidanceWindow BoundWindow => window;
            public object LastData { get; private set; }
            public Action<object> OnOpenCallback;

            public override void OnOpen(object data)
            {
                LastData = data;
                EventLog.Add("open:" + data);
                OnOpenCallback?.Invoke(data);
            }

            public override void OnClose() { }
            public override void OnFocus() { }
        }

        private sealed class SecondTestWindow : UIVirtualWindow<GuidanceWindow>
        {
            public GuidanceWindow BoundWindow => window;
            public object LastData { get; private set; }
            public Action<object> OnOpenCallback;

            public override void OnOpen(object data)
            {
                LastData = data;
                EventLog.Add("open:" + data);
                OnOpenCallback?.Invoke(data);
            }

            public override void OnClose() { }
            public override void OnFocus() { }
        }

        private sealed class TestVirtualWindow : UIVirtualWindow<GuidanceWindow>
        {
            public GuidanceWindow BoundWindow => window;
            public object LastData { get; private set; }

            public override void OnOpen(object data)
            {
                LastData = data;
            }

            public override void OnClose() { }
            public override void OnFocus() { }
        }

        [WindowInfo(MissingPrefabPath)]
        private sealed class MissingPrefabWindow : UIWindow
        {
            public override void OnOpen(object data) { }
            public override void OnClose() { }
        }

        [WindowInfo(EmptyPrefabPath)]
        private sealed class BadPrefabWindow : UIWindow
        {
            public override void OnOpen(object data) { }
            public override void OnClose() { }
        }

        private sealed class MissingInfoTestWindow : UIWindow
        {
            public override void OnOpen(object data) { }
            public override void OnClose() { }
        }
    }
}
