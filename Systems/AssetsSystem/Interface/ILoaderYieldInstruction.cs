using System;

namespace PowerCellStudio
{
    public interface ILoaderYieldInstruction : IDisposable
    {
        public bool isDone { get; }
        public bool autoRelease { get; }
        internal void Fail();
        internal bool SetAsset(object loadedAsset);
    }
    
    public interface ILoaderYieldInstruction<T> : ILoaderYieldInstruction
    {
        public void SetAsset(T loadedAsset);
    }
}