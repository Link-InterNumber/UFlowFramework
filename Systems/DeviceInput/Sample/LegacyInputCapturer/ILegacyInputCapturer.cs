using System;

namespace PowerCellStudio.Sample
{
    public interface ILegacyInputCapturer<TKey> : IDisposable
    {
        bool TryGetEvent(out InputEvent<TKey> inputEvent);
    }
}