using System;

namespace PowerCellStudio
{
    public class CacheRef<T> : IDisposable where T : UnityEngine.Object
    {
        private T _asset;
        private int _refCount;
        public int refCount => _refCount;
        
        public CacheRef(T asset, int disposeRefLine)
        {
            _asset = asset;
            _refCount = disposeRefLine;
        }
        
        public T asset => _asset;
        
        public bool isAlive => _refCount > 0;

        public void AddRef(int addValue)
        {
            if (addValue <= 0) return;
            if (_refCount < 0) _refCount = 0;
            _refCount += addValue;
        }

        public void DeRef(int delValue)
        {
            if (_refCount < 1 || delValue <= 0) return;
            _refCount -= delValue;
            if (_refCount < 0) _refCount = 0;
        }

        public void Dispose()
        {
            _asset =  null;
            _refCount = 0;
        }
    }
}
