using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;
using Object = UnityEngine.Object;

namespace PowerCellStudio
{
    public partial class AssetsBundleManager : IAssetManager//<AssetAssetLoader>
    {
        public static bool simulateAssetBundleInEditor = true;
        /// <summary>
        /// 卸载bundle的引用计数下限
        /// </summary>
        public static int disposeRefLine = 0;

        public static float delayUnloadDuration = 10f;

        private bool _inited = false;
        
        public AssetInitState initState { get; private set; }
        public float initProcess { get; private set; }

        private MonoBehaviour _coroutineRunner;

        public void Init(MonoBehaviour coroutineRunner, Action callBack)
        {
            if (_inited)
            {
                AssetLogger.LogWarning("AssetsBundleManager has been initialized");
                callBack?.Invoke();
                return;
            }
            _loadPlan = new LoadPlan();
            _loadedAssets = new LoadedCache<Object>();
            _loadingAssets = new AssetLoadingHolder();
            _loadedBundles = new LoadedCache<AssetBundle>();
            _loadingBundles = new BundleLoadingHolder();
            _bundleRefCountBuffer.Clear();
            _removedAssetHolder = new GameObject("RemovedAssetHolder").AddComponent<RemovedAssetHolder>();
            GameObject.DontDestroyOnLoad(_removedAssetHolder.gameObject);
            
#if UNITY_EDITOR
            if (!simulateAssetBundleInEditor)
            {
                _inited = true;
                initState = AssetInitState.Complete;
                initProcess = 1f;
                AssetLogger.Log("AssetsBundleManager inited successfully");
                callBack?.Invoke();
                return;
            }
#endif
            _coroutineRunner = coroutineRunner;
            _coroutineRunner.StartCoroutine(InitHandler(callBack));
            EventManager.instance.onClearUnusedAsset.AddListener(ClearUnusedAsset);
        }

        void IAssetManager.Deinit()
        {
            EventManager.instance.onClearUnusedAsset.RemoveListener(ClearUnusedAsset);
            initState = AssetInitState.InitModule;
            initProcess = 0f;
            if (!_inited) return;
            _inited = false;
            _loadPlan.Clear();
            var loadedAsset = _loadedAssets.GetAll();
            foreach (var keyValuePair in loadedAsset)
            {
                var asset = keyValuePair.Value;
                if (asset.asset)
                {
                    Resources.UnloadAsset(asset.asset);
                    asset.Dispose();
                }
            }
            _loadedAssets.Clear();
            
            _loadingAssets.Clear();
            
            var loadedBundle = _loadedBundles.GetAll();
            foreach (var keyValuePair in loadedBundle)
            {
                var bundle = keyValuePair.Value;
                if (bundle.asset)
                {
                    bundle.asset.Unload(true);
                    bundle.Dispose();
                }
            }
            _loadedBundles.Clear();
            
            _loadingBundles.Clear();
            _bundleRefCountBuffer.Clear();
            if (_removedAssetHolder)
            {
                _removedAssetHolder.Clear();
                GameObject.Destroy(_removedAssetHolder.gameObject);
                _removedAssetHolder = null;
            }
        }

        private IEnumerator InitHandler(Action callBack)
        {
            _bundleFoldName = MainBundleName;
            initState = AssetInitState.CheckForResourceUpdates;
            initProcess = 0f;
            yield return InitializeRemoteBundleManifest();
            initState = AssetInitState.InitModule;
            initProcess = 0f;
            yield return InitPathMap();
            if (_bundleIndex == null) yield break;
            initProcess = 0.3f;
            yield return GetBundleManifest();
            initProcess = 0.6f;
            GetAssetsBundleAsync("default");
            while (_loadingBundles.IsLoading("default"))
            {
                yield return null;
            }
            initProcess = 0.9f;
            if ((_loadedBundles.TryGetCache("default", out var loaded) && loaded)
                || (_removedAssetHolder && _removedAssetHolder.IsHolding("default")))
            {
                AddBundleRef("default");
            }
            else
            {
                AssetLogger.LogError("default bundle did not exit!");
            }
            _inited = true;
            AssetLogger.Log("AssetsBundleManager inited successfully");
            initProcess = 1f;
            initState = AssetInitState.Complete;
            callBack?.Invoke();
        }
    }
}
