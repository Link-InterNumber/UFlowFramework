using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// Play 跨域预览目标身份（ticket 10）：进入 Play 前/退出 Play 时把目标的 <see cref="GlobalObjectId"/> 与所属专用场景路径
    /// 写入 <see cref="SessionState"/>（只存字符串身份，不存快照/对象引用/实例 ID/名字/层级路径）；Play 域与退出后的 EditMode
    /// 域重新解析并校验同一性。同名/同路径的另一个实例、被删除的对象、错误场景或 persistent 资产一律拒绝。
    /// </summary>
    internal static class ActPreviewPlayIdentity
    {
        /// <summary>进入 Play 前捕获的目标 GID（窗口按钮或 Unity 自带 Play 入口共用）。</summary>
        public const string EntryTargetGidKey = "UFlow.ActEditor.PlayPreview.TargetGid";

        /// <summary>进入 Play 前目标所属专用场景路径。</summary>
        public const string EntryScenePathKey = "UFlow.ActEditor.PlayPreview.TargetScenePath";

        /// <summary>退出 Play 时捕获的当前目标 GID：退出后 EditMode 域按它恢复「仍存在的同一对象」。</summary>
        public const string ReturnTargetGidKey = "UFlow.ActEditor.PlayPreview.ReturnTargetGid";

        /// <summary>退出 Play 时目标所属专用场景路径。</summary>
        public const string ReturnScenePathKey = "UFlow.ActEditor.PlayPreview.ReturnTargetScenePath";

        /// <summary>GID 是否有有效身份（未保存/未命名场景对象的全零 GID 无效）。</summary>
        public static bool IsValid(GlobalObjectId id)
        {
            return id.identifierType != 0 && id.targetObjectId != 0;
        }

        /// <summary>
        /// 为当前目标捕获可跨域使用的身份：必须是已保存场景路径内、已加载的非 Preview Scene 里的场景对象（非 persistent 资产）。
        /// 未保存/未命名场景对象得到全零 GID → 返回 false（不会用名字/路径兜底）。
        /// </summary>
        public static bool TryCapture(GameObject target, out string gidText)
        {
            gidText = null;
            if (target == null)
            {
                return false;
            }

            if (EditorUtility.IsPersistent(target) || AssetDatabase.Contains(target))
            {
                return false;
            }

            var scene = target.scene;
            if (!scene.IsValid() || !scene.isLoaded || string.IsNullOrEmpty(scene.path) || EditorSceneManager.IsPreviewScene(scene))
            {
                return false;
            }

            GlobalObjectId id;
            try
            {
                id = GlobalObjectId.GetGlobalObjectIdSlow(target);
            }
            catch (Exception)
            {
                return false;
            }

            if (!IsValid(id))
            {
                return false;
            }

            gidText = id.ToString();
            return true;
        }

        /// <summary>
        /// 按 GID + 专用场景路径解析并校验「仍是同一个对象」：TryParse 成功 → 解析到 GameObject → 非 persistent → 场景已加载且
        /// 路径等于期望的专用场景路径（同时仍是当前生效专用路径）→ GID round-trip 相等。任一失败返回 false 并给出可读原因，
        /// 绝不按同名/同路径/层级兜底。
        /// </summary>
        public static bool TryResolve(string gidText, string expectedScenePath, out GameObject target, out string reason)
        {
            target = null;
            reason = null;
            if (string.IsNullOrEmpty(gidText))
            {
                reason = "没有跨 Play 域的目标身份记录。";
                return false;
            }

            GlobalObjectId id;
            if (!GlobalObjectId.TryParse(gidText, out id) || !IsValid(id))
            {
                reason = "跨 Play 域的目标身份记录无效（无法解析出有效 GlobalObjectId）。";
                return false;
            }

            var dedicatedPath = string.IsNullOrEmpty(expectedScenePath)
                ? ActPreviewSceneService.GetDedicatedScenePath()
                : expectedScenePath;
            if (!ActPreviewSceneService.PathsEqual(dedicatedPath, ActPreviewSceneService.GetDedicatedScenePath()))
            {
                reason = "目标身份所属的专用 ACT 场景路径已变更，旧目标不再保留。";
                return false;
            }

            UnityEngine.Object resolved;
            try
            {
                resolved = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id);
            }
            catch (Exception)
            {
                resolved = null;
            }

            var go = resolved as GameObject;
            if (go == null)
            {
                reason = "重载后找不到原预览目标（对象已不存在、被删除或场景未加载），已清空目标。";
                return false;
            }

            if (EditorUtility.IsPersistent(go) || AssetDatabase.Contains(go))
            {
                reason = "跨 Play 域解析到的是 Project 资产而不是场景对象，已拒绝并清空目标。";
                return false;
            }

            var scene = go.scene;
            if (!scene.IsValid() || !scene.isLoaded || EditorSceneManager.IsPreviewScene(scene))
            {
                reason = "跨 Play 域解析到的对象不在已加载的有效场景中，已清空目标。";
                return false;
            }

            if (!ActPreviewSceneService.PathsEqual(scene.path, dedicatedPath))
            {
                reason = "跨 Play 域解析到的对象不属于原专用 ACT 场景，已清空目标。";
                return false;
            }

            GlobalObjectId roundTrip;
            try
            {
                roundTrip = GlobalObjectId.GetGlobalObjectIdSlow(go);
            }
            catch (Exception)
            {
                roundTrip = default(GlobalObjectId);
            }

            if (!IsValid(roundTrip) || !roundTrip.Equals(id))
            {
                reason = "跨 Play 域解析到的不是同一个对象（GID round-trip 不匹配），已清空目标。";
                return false;
            }

            target = go;
            return true;
        }

        /// <summary>把当前目标身份写入「进入 Play」handoff 键；无效目标/全零 GID 时清空旧 handoff（不兜底）。</summary>
        public static bool TryWriteEntryHandoff(GameObject target)
        {
            ClearEntryHandoff();
            if (target == null || !TryCapture(target, out var gid))
            {
                return false;
            }

            SessionState.SetString(EntryTargetGidKey, gid);
            SessionState.SetString(EntryScenePathKey, target.scene.path);
            return true;
        }

        /// <summary>读取「进入 Play」handoff：两个键都非空才算存在。</summary>
        public static bool TryReadEntryHandoff(out string gidText, out string scenePath)
        {
            gidText = SessionState.GetString(EntryTargetGidKey, string.Empty);
            scenePath = SessionState.GetString(EntryScenePathKey, string.Empty);
            return !string.IsNullOrEmpty(gidText) && !string.IsNullOrEmpty(scenePath);
        }

        /// <summary>清空「进入 Play」handoff 键。</summary>
        public static void ClearEntryHandoff()
        {
            SessionState.EraseString(EntryTargetGidKey);
            SessionState.EraseString(EntryScenePathKey);
        }

        /// <summary>把退出 Play 时的当前目标身份写入「退出后恢复」handoff 键；无效时清空。</summary>
        public static bool TryWriteReturnHandoff(GameObject target)
        {
            ClearReturnHandoff();
            if (target == null || !TryCapture(target, out var gid))
            {
                return false;
            }

            SessionState.SetString(ReturnTargetGidKey, gid);
            SessionState.SetString(ReturnScenePathKey, target.scene.path);
            return true;
        }

        /// <summary>读取「退出后恢复」handoff：两个键都非空才算存在。</summary>
        public static bool TryReadReturnHandoff(out string gidText, out string scenePath)
        {
            gidText = SessionState.GetString(ReturnTargetGidKey, string.Empty);
            scenePath = SessionState.GetString(ReturnScenePathKey, string.Empty);
            return !string.IsNullOrEmpty(gidText) && !string.IsNullOrEmpty(scenePath);
        }

        /// <summary>清空「退出后恢复」handoff 键。</summary>
        public static void ClearReturnHandoff()
        {
            SessionState.EraseString(ReturnTargetGidKey);
            SessionState.EraseString(ReturnScenePathKey);
        }

        /// <summary>清空全部 Play 跨域 handoff 键（进入/退出）。</summary>
        public static void ClearHandoff()
        {
            ClearEntryHandoff();
            ClearReturnHandoff();
        }
    }
}
