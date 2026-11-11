using System.Collections.Generic;

namespace PowerCellStudio
{
    /// <summary>
    /// 按 64 位块稀疏保存状态，空块不占用存储项。
    /// Stores states in sparse 64-bit blocks, omitting empty blocks.
    /// </summary>
    public class BitsState
    {
        private readonly Dictionary<int, ulong> bits;

        public BitsState()
        {
            bits = new Dictionary<int, ulong>();
        }

        public void SetState(int stateIndex, bool state)
        {
            if (stateIndex < 0)
            {
                LinkLogger.LogError($"State index must be non-negative: {stateIndex}");
                return;
            }
            // 64位一个ulong
            var index = stateIndex / 64;
            var bitIndex = stateIndex % 64;
            bits.TryGetValue(index, out var value);
            value = state ? value | (1UL << bitIndex) : value & ~(1UL << bitIndex);
            if (value == 0) bits.Remove(index);
            else bits[index] = value;
        }

        public bool GetState(int stateIndex)
        {
            if (stateIndex < 0)
            {
                LinkLogger.LogError($"State index must be non-negative: {stateIndex}");
                return false;
            }
            var index = stateIndex / 64;
            var bitIndex = stateIndex % 64;
            return bits.TryGetValue(index, out var value) && (value & (1UL << bitIndex)) != 0;
        }

        public void Clear()
        {
            bits.Clear();
        }

        public void SetBatchState(bool states, params int[] stateIndex)
        {
            foreach (var index in stateIndex)
            {
                SetState(index, states);
            }
        }

        public bool IsMatch(params int[] stateIndices)
        {
            foreach (var stateIndex in stateIndices)
            {
                if (!GetState(stateIndex))
                    return false;
            }
            return true;
        }
    }
}