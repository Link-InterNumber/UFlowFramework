#if UNITY_EDITOR
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace PowerCellStudio.EditorLoader
{
    public class EditorFallbackLoader : IAssetLoader
    {
        private int _index;
        public int index => _index;

        private bool _spawned;
        public bool spawned => _spawned;
        public string tag { get; set; }
        
        private Dictionary<string, Object> loadedAssets = new Dictionary<string, Object>();
        
        public EditorFallbackLoader(string tag = "")
        {
            this.tag = tag;
            _index = IndexGetter.instance.Get<EditorFallbackLoader>();
        }

        private bool TryGetFromCache<T>(string assetPath, out T cache)
            where T : Object
        {
            if (loadedAssets.TryGetValue(assetPath, out var asset))
            {
                if (asset is T casedAsset)
                {
                    cache = casedAsset;
                    return true;
                }
            }
            cache = null;
            return false;
        }
        
        public void Init()
        {
            if (loadedAssets == null)
            {
                loadedAssets = new Dictionary<string, Object>();
            }
            _spawned = true;
        }

        public void Deinit()
        {
            loadedAssets?.Clear();
            loadedAssets = null;
            _spawned = false;
        }

        private bool CheckSpawnState()
        {
            if (!_spawned)
            {
                Debug.LogError("EditorFallbackLoader is not spawned. Please call Init() before using it.");
                return false;
            }
            return true;
        }

        public bool Release(string address)
        {
            if (!CheckSpawnState()) return false;
            return loadedAssets.Remove(address);
        }

        public bool IsLoading(string address)
        {
            return false;
        }

        public bool IsAnyLoading()
        {
            return false;
        }

        public void LoadAsync<T>(string address, OnLoadSuccess<T> onSuccess, OnLoadFailed onFail = null) where T : Object
        {
            if (!CheckSpawnState())
            {
                onFail?.Invoke();
                return;
            }
            if (TryGetFromCache(address, out T cachedAsset))
            {
                onSuccess?.Invoke(cachedAsset);
                return;
            }
            var asset = AssetDatabase.LoadAssetAtPath<T>(address);
            if (asset)
            {
                loadedAssets[address] = asset;
                onSuccess?.Invoke(asset);
            }
            else onFail?.Invoke();
        }

        public Task<T> LoadTask<T>(string address) where T : Object
        {
            if (!CheckSpawnState()) return Task.FromResult<T>(null);
            if (TryGetFromCache(address, out T cachedAsset))
            {
                return Task.FromResult(cachedAsset);
            }
            var asset = AssetDatabase.LoadAssetAtPath<T>(address);
            if (asset) loadedAssets[address] = asset;
            return Task.FromResult(asset);
        }

        public LoaderYieldInstruction<T> LoadAsYieldInstruction<T>(string address) where T : Object
        {
            if (!CheckSpawnState()) return null;
            if (TryGetFromCache(address, out T cachedAsset))
            {
                var yieldInstruction = new LoaderYieldInstruction<T>(address);
                yieldInstruction.SetAsset(cachedAsset);
                return yieldInstruction;
            }
            else
            {
                var asset = AssetDatabase.LoadAssetAtPath<T>(address);
                var yieldInstruction = new LoaderYieldInstruction<T>(address);
                yieldInstruction.SetAsset(asset);
                return yieldInstruction;
            }
        }

        public void AsyncLoadNInstantiate(string address, OnLoadSuccess<GameObject> onSuccess, OnLoadFailed onFail = null)
        {
            if (!CheckSpawnState())
            {
                onFail?.Invoke();
                return;
            }

            if (TryGetFromCache(address, out GameObject cachedAsset))
            {
                var go = GameObject.Instantiate(cachedAsset);
                onSuccess?.Invoke(go);
            }
            else
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(address);
                if (!asset)
                {
                    onFail?.Invoke();
                    return;
                }
                var go = GameObject.Instantiate(asset);
                if (asset)
                {
                    loadedAssets[address] = asset;
                    onSuccess?.Invoke(go);
                }
                else onFail?.Invoke();
            }
        }

        public void AsyncLoadNInstantiate(string address, Transform parent, OnLoadSuccess<GameObject> onSuccess, OnLoadFailed onFail = null)
        {
            if (!CheckSpawnState())
            {
                onFail?.Invoke();
                return;
            }
            if (TryGetFromCache(address, out GameObject cachedAsset))
            {
                var go = GameObject.Instantiate(cachedAsset, parent);
                onSuccess?.Invoke(go);
            }
            else
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(address);
                if (!asset)
                {
                    onFail?.Invoke();
                    return;
                }
                var go = GameObject.Instantiate(asset, parent);
                if (asset)
                {
                    loadedAssets[address] = asset;
                    onSuccess?.Invoke(go);
                }
                else onFail?.Invoke();
            }
        }

        public void LoadAllAsync<T>(string label, OnLoadSuccess<IList<T>> onSuccess, OnLoadFailed onFail = null) where T : Object
        {
            if (!CheckSpawnState())
            {
                onFail?.Invoke();
                return;
            }
            var result = new List<T>();
            
            var assets = AssetDatabase.LoadAllAssetsAtPath(label);
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] is T casedAsset) result.Add(casedAsset);
                loadedAssets[AssetDatabase.GetAssetPath(assets[i])] = assets[i];
            }
            
            var subAssets = AssetDatabase.LoadAllAssetRepresentationsAtPath(label);
            for (int i = 0; i < subAssets.Length; i++)
            {
                if (subAssets[i] is T casedAsset) result.Add(casedAsset);
                loadedAssets[$"{label}[{subAssets[i].name}]"] = subAssets[i];
            }
            if (result.Count == 0)
            {
                onFail?.Invoke();
                return;
            }
            onSuccess?.Invoke(result);
        }

        public IEnumerable<string> GetAllLoadedAssets()
        {
            if (!CheckSpawnState())
            {
                yield break;
            }
            foreach (var key in loadedAssets.Keys)
            {
                yield return key;
            }
        }
    }
}
#endif
