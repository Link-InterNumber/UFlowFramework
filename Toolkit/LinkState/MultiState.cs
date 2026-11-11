using System.Collections.Generic;

namespace PowerCellStudio
{
    /// <summary>
    /// 稀疏保存为真的非负状态索引，内存占用随真值数量增长。
    /// Stores true non-negative state indices sparsely; memory scales with the number of true states.
    /// </summary>
    public class MultiState
    {
        private readonly HashSet<int> bits;

        public MultiState()
        {
            bits = new HashSet<int>();
        }

        public void SetState(int stateIndex, bool state)
        {
            if (stateIndex < 0)
            {
                LinkLogger.LogError($"State index must be non-negative: {stateIndex}");
                return;
            }

            if (state) bits.Add(stateIndex);
            else bits.Remove(stateIndex);
        }

        public bool GetState(int stateIndex)
        {
            if (stateIndex < 0)
            {
                LinkLogger.LogError($"State index must be non-negative: {stateIndex}");
                return false;
            }

            return bits.Contains(stateIndex);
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