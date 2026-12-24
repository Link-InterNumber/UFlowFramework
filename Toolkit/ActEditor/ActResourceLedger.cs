using System;
using System.Collections.Generic;
using UnityEngine;

namespace PowerCellStudio.Act
{
    /// <summary>
    /// 资源型内置节点（音效 <see cref="AudioClip"/>、特效 Prefab <see cref="GameObject"/>）的会话级资源账本
    /// （<see cref="ActPlaybackPass"/>）：同一会话内每个地址只向 <see cref="IAssetLoader"/> 发起一次
    /// <c>LoadAsync&lt;T&gt;</c>（多个节点共享同一地址时只加载一次），全部等待者收到同一结果；只有**已接受**
    /// （成功回调在会话仍存活时到达且资源非 null）的地址在会话释放时经 <see cref="IAssetLoader.Release(string)"/>
    /// 恰好归还一次，并清空引用。加载失败/空资源/加载器异常的地址不归还（它们从未被账本受理）；会话释放后才到达的
    /// 迟到回调按 generation 忽略，不触碰新会话或已归还的加载器。
    /// </summary>
    /// <remarks>
    /// <para><b>所有权：</b>加载器由调用方（<see cref="ActRunner"/>）持有与归还；本账本只借用它发起加载与释放地址。
    /// 会话 Dispose（停止/失败/自然结束/重播清理/销毁）→ 内核释放本通道 → 逐个已接受地址 Release 一次。
    /// 与 07 的 <see cref="ActAnimationClipLedger"/> 语义一致、按资源类型独立成账本，互不影响。</para>
    /// <para><b>同步结算：</b>加载器可能在 <c>LoadAsync</c> 返回前就同步调用 onSuccess/onFail（缓存命中/已完成的
    /// handle/测试同步 fake）。此时同址第 1 个 waiter 在发起加载的 <see cref="Prepare"/> 内被结算，随后登记的第 2..n 个
    /// waiter 由 <see cref="Prepare"/> 立即以已结算结果回调（见 <see cref="Entry.Settled"/> 分支），确保同址多个节点
    /// 都能完成 Prepare 计数，不会永久停在 Preparing。</para>
    /// <para><b>迟到回调：</b>Dispose 时递增 generation 并置 _disposed；异步成功/失败回调先比较 generation，
    /// 过期直接忽略（不写账本、不调用等待者、不调用 Release —— 加载器此时可能已归还并复用给别的会话）。</para>
    /// <para><b>分配：</b>只在编译/准备/释放阶段分配；不参与逐帧求值。</para>
    /// </remarks>
    internal sealed class ActResourceLedger<T> : ActPlaybackPass where T : UnityEngine.Object
    {
        private sealed class Entry
        {
            public string Address;
            public T Asset;
            public bool Requested;
            public bool Settled;
            public bool Accepted;
            public bool Released;
            public string FailureDetail;
            public List<Action<bool, string>> Waiters;
        }

        private readonly IAssetLoader _loader;
        private readonly Action _onAccepted;
        private readonly Action _onReleased;
        private Entry[] _entries = Array.Empty<Entry>();
        private int _count;
        private bool _disposed;
        private int _generation;

        /// <summary>
        /// 创建账本。<paramref name="onAccepted"/> 在某个地址的成功回调被会话受理时调用一次；
        /// <paramref name="onReleased"/> 在该地址经 <see cref="IAssetLoader.Release(string)"/> 归还成功时调用一次。
        /// 两者仅用于诊断计数，可为 null。
        /// </summary>
        public ActResourceLedger(IAssetLoader loader, Action onAccepted = null, Action onReleased = null)
        {
            _loader = loader;
            _onAccepted = onAccepted;
            _onReleased = onReleased;
        }

        /// <summary>已接受且尚未归还的地址数量（诊断/测试用）。Accepted-but-unreleased address count.</summary>
        internal int OutstandingCount
        {
            get
            {
                var count = 0;
                for (var i = 0; i < _count; i++)
                {
                    var entry = _entries[i];
                    if (entry.Accepted && !entry.Released)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        /// <summary>
        /// 取得地址对应的账本槽位；同一地址（序数比较）复用同一槽位。只在 CreateRuntime（编译期）调用。
        /// Returns the slot for an address, reusing it for duplicates.
        /// </summary>
        public int Acquire(string address)
        {
            if (string.IsNullOrEmpty(address))
            {
                throw new ArgumentException("资源地址不能为空。", nameof(address));
            }

            for (var i = 0; i < _count; i++)
            {
                if (string.Equals(_entries[i].Address, address, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            if (_count == _entries.Length)
            {
                Array.Resize(ref _entries, Math.Max(4, _entries.Length * 2));
            }

            var index = _count++;
            _entries[index] = new Entry { Address = address };
            return index;
        }

        /// <summary>
        /// 某个节点运行时在 Prepare 阶段请求就绪：首次请求向加载器发起 <c>LoadAsync&lt;T&gt;</c>，之后同地址请求只登记
        /// 等待者。结果通过 <paramref name="waiter"/>(ok, detail) 回调一次。若该地址已结算（例如加载器在
        /// <c>LoadAsync</c> 内同步回调了成功/失败），后注册的等待者立即以已结算结果回调一次：不重新加载、
        /// 不重复 Release，也不会让内核 Prepare 计数悬空。
        /// </summary>
        public void Prepare(int slot, Action<bool, string> waiter)
        {
            if (waiter == null)
            {
                return;
            }

            if (_disposed || slot < 0 || slot >= _count)
            {
                waiter(false, "会话已取消");
                return;
            }

            var entry = _entries[slot];

            // 已结算：同址第一个节点的 LoadAsync 可能在返回前就同步回调（缓存命中），此时 entry.Settled 已为 true、
            // Waiters 已被清空。后注册的 waiter 必须立刻拿到同一结果；否则内核 _prepareRemaining 永不归零 → 永久 Preparing。
            if (entry.Settled)
            {
                var accepted = entry.Accepted && entry.Asset != null;
                var detail = accepted ? null : (entry.FailureDetail ?? "加载失败回调");
                waiter(accepted, detail);
                return;
            }

            if (entry.Waiters == null)
            {
                entry.Waiters = new List<Action<bool, string>>(2);
            }

            entry.Waiters.Add(waiter);
            if (entry.Requested)
            {
                return;
            }

            entry.Requested = true;
            var generation = _generation;
            var capturedSlot = slot;
            try
            {
                _loader.LoadAsync<T>(entry.Address,
                    asset => OnLoaded(generation, capturedSlot, asset),
                    () => OnFailed(generation, capturedSlot, "加载失败回调"));
            }
            catch (Exception exception)
            {
                // 加载器同步抛异常：按该地址加载失败结算，让会话进入 Error 而不是挂起/抛出。
                OnFailed(generation, capturedSlot, "加载器异常：" + exception.Message);
            }
        }

        private void OnLoaded(int generation, int slot, T asset)
        {
            if (_disposed || generation != _generation)
            {
                return;
            }

            if (slot < 0 || slot >= _count)
            {
                return;
            }

            var entry = _entries[slot];
            if (entry.Settled)
            {
                return;
            }

            if (asset == null)
            {
                FailEntry(entry, "加载器返回了空资源");
                return;
            }

            entry.Settled = true;
            entry.Accepted = true;
            entry.Asset = asset;
            entry.FailureDetail = null;
            _onAccepted?.Invoke();
            CompleteWaiters(entry, true, null);
        }

        private void OnFailed(int generation, int slot, string detail)
        {
            if (_disposed || generation != _generation)
            {
                return;
            }

            if (slot < 0 || slot >= _count)
            {
                return;
            }

            var entry = _entries[slot];
            if (entry.Settled)
            {
                return;
            }

            FailEntry(entry, detail ?? "加载失败回调");
        }

        private static void FailEntry(Entry entry, string detail)
        {
            entry.Settled = true;
            entry.Accepted = false;
            entry.Asset = null;
            entry.FailureDetail = detail;
            CompleteWaiters(entry, false, detail);
        }

        private static void CompleteWaiters(Entry entry, bool success, string detail)
        {
            var waiters = entry.Waiters;
            entry.Waiters = null;
            if (waiters == null)
            {
                return;
            }

            // 逐个通知；内核的 OnNodePrepared 可能同步触发 FailPreparing/Dispose（随后的等待者回调会被内核按
            // generation 忽略）。调用方保证等待者回调不抛出。
            for (var i = 0; i < waiters.Count; i++)
            {
                waiters[i](success, detail);
            }
        }

        /// <summary>槽位对应的已加载资源；未接受/已释放/已取消时返回 null。Loaded asset for a slot, or null.</summary>
        public T GetAsset(int slot)
        {
            if (_disposed || slot < 0 || slot >= _count)
            {
                return null;
            }

            var entry = _entries[slot];
            return entry.Accepted && !entry.Released ? entry.Asset : null;
        }

        /// <summary>槽位失败时的原因文本；未失败时返回 null。Failure detail for a slot, or null.</summary>
        public string GetFailureDetail(int slot)
        {
            if (slot < 0 || slot >= _count)
            {
                return null;
            }

            return _entries[slot].FailureDetail;
        }

        /// <summary>
        /// 会话释放：让迟到回调失效，并对每个已接受且未归还的地址调用一次 <see cref="IAssetLoader.Release(string)"/>；
        /// 幂等。未完成的请求不调用 Release（由归还加载器的一方等待/清理）。
        /// </summary>
        public override void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _generation++;
            Exception firstFailure = null;
            for (var i = 0; i < _count; i++)
            {
                var entry = _entries[i];
                entry.Waiters = null;
                if (!entry.Accepted || entry.Released)
                {
                    continue;
                }

                entry.Released = true;
                entry.Asset = null;
                if (_loader == null)
                {
                    continue;
                }

                try
                {
                    _loader.Release(entry.Address);
                    _onReleased?.Invoke();
                }
                catch (Exception exception)
                {
                    if (firstFailure == null)
                    {
                        firstFailure = exception;
                    }
                }
            }

            if (firstFailure != null)
            {
                throw new InvalidOperationException("释放资源失败：" + firstFailure.Message, firstFailure);
            }
        }
    }
}
