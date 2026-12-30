using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace PowerCellStudio
{
    public class AssetLoadingHolder
    {
        private Dictionary<string, List<ILoaderYieldInstruction>>  _onloading;
        
        public AssetLoadingHolder()
        {
            _onloading = new Dictionary<string, List<ILoaderYieldInstruction>>();
        }

        public void Clear()
        {
            foreach (var handler in _onloading.Values)
            {
                for (var i = 0; i < handler.Count; i++)
                {
                    var loadHandler = handler[i];
                    if (loadHandler != null)
                    {
                        loadHandler.Fail();
                    }
                }
                ListPool<ILoaderYieldInstruction>.Release(handler);
            }
            _onloading.Clear();
        }

        public bool IsLoading(string assetPath)
        {
            return _onloading.ContainsKey(assetPath);
        }

        public void RemoveLoading(string assetPath)
        {
            if (_onloading.TryGetValue(assetPath, out var handler))
            {
                ListPool<ILoaderYieldInstruction>.Release(handler);
                _onloading.Remove(assetPath);
            }
        }
        
        public bool TryGetLoadingHandle(string assetPath, out List<ILoaderYieldInstruction> handlerChain)
        {
            return _onloading.TryGetValue(assetPath, out handlerChain);
        }

        public void AddLoadingHandle(string assetPath, ILoaderYieldInstruction handler)
        {
            // if (handler == null)
            // {
            //     AssetLogger.LogError($"Trying to add null handler for asset {assetPath}");
            //     return;
            // }
            if (_onloading.TryGetValue(assetPath, out var handlerChain))
            {
                handlerChain.Add(handler);
            }
            else
            {
                handlerChain = ListPool<ILoaderYieldInstruction>.Get();
                handlerChain.Add(handler);
                _onloading[assetPath] = handlerChain;
            }
        }

        public int SetLoaded(string assetPath, Object asset)
        {
            var refCount = 0;
            if (_onloading.TryGetValue(assetPath, out var handler))
            {
                foreach (var h in handler)
                {
                    if (h == null || h.isDone) continue;
                    if (asset == null)
                    {
                        h.Fail();
                        continue;
                    }
                    if (!h.SetAsset(asset)) continue;
                    refCount++;
                }
                ListPool<ILoaderYieldInstruction>.Release(handler);
            }
            _onloading.Remove(assetPath);
            return refCount;
        }
    }
}
