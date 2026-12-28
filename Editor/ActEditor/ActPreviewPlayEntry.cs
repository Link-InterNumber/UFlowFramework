using System;
using PowerCellStudio;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 「Play 模式预览」的 Unity Play 入口/退出 seam（ticket 10）：窗口按钮经它请求 Unity 进入 Play、退出 Play 与
    /// 走标准保存提示，EditMode 测试注入 fake 验证顺序/取消/确认/幂等，不在 NUnit 中触发真实模态或真实 Play。
    /// 默认实现只调用 Unity 原生入口；不克隆目标、不建临时场景/相机、不设 playModeStartScene、不隔离其它已加载场景。
    /// </summary>
    public interface IActPlayEntry
    {
        /// <summary>
        /// Unity 标准保存提示（保存 / 不保存 / 取消）。返回 true 表示可以继续进入 Play（用户点保存或不保存；没有脏场景时直接 true），
        /// 返回 false 表示用户取消（调用方不得进入 Play，也不得私自保存场景）。
        /// </summary>
        bool ConfirmSaveForPlay();

        /// <summary>只请求 Unity 进入 Play（<c>EditorApplication.EnterPlaymode()</c>）：不调用当前 Act 的播放。</summary>
        void EnterPlay();

        /// <summary>请求退出 Unity Play（<c>EditorApplication.isPlaying = false</c>）。</summary>
        void ExitPlay();
    }

    /// <summary>默认 <see cref="IActPlayEntry"/>：真实 Unity 标准保存提示 / Play 申请 / 退出申请。</summary>
    public sealed class UnityActPlayEntry : IActPlayEntry
    {
        /// <inheritdoc />
        public bool ConfirmSaveForPlay()
        {
            // Unity 标准「保存 / 不保存 / 取消」对话框：问当前所有被修改的场景（含专用场景与工作场景）。
            // 保存 / 不保存返回 true，取消返回 false；无脏场景时不弹窗直接返回 true。
            return EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
        }

        /// <inheritdoc />
        public void EnterPlay()
        {
            EditorApplication.EnterPlaymode();
        }

        /// <inheritdoc />
        public void ExitPlay()
        {
            EditorApplication.isPlaying = false;
        }
    }

    /// <summary>
    /// 临时预览 <see cref="ActRunner"/> 的默认加载器入口（EditMode 与 Play 域真实对象预览共用）：
    /// 优先使用 UFlow 的 <see cref="AssetUtils.SpawnLoader(string)"/>（宿主已初始化加载器池则复用池/Addressables 加载器），
    /// 未初始化池时回退真实 <see cref="ResourceAssetLoader"/>；返回的加载器由 <see cref="Release"/> 恰好归还一次。
    /// </summary>
    internal static class ActPreviewDefaultLoader
    {
        private static readonly System.Collections.Generic.Dictionary<IAssetLoader, bool> OwnedUnpooledLoaders =
            new System.Collections.Generic.Dictionary<IAssetLoader, bool>();

        public static IAssetLoader Spawn()
        {
            var loader = AssetUtils.SpawnLoader("ActPreview");
            if (loader == null)
            {
                loader = new ResourceAssetLoader();
            }

            var unpooled = !loader.spawned;
            if (unpooled)
            {
                loader.Init();
            }

            OwnedUnpooledLoaders[loader] = unpooled;
            return loader;
        }

        public static void Release(IAssetLoader loader)
        {
            if (loader == null)
            {
                return;
            }

            var unpooled = OwnedUnpooledLoaders.TryGetValue(loader, out var flag) && flag;
            OwnedUnpooledLoaders.Remove(loader);
            if (unpooled)
            {
                loader.Deinit();
                return;
            }

            AssetUtils.DeSpawnLoader(loader);
        }
    }
}
