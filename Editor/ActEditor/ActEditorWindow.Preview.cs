using System;
using System.Collections.Generic;
using System.Globalization;
using PowerCellStudio.Act;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// ActEditorWindow 的隔离预览 UI 与生命周期接线：工具条预览控制（目标选择、播放/暂停/停止、循环、速度、时间、Play 模式预览）、
    /// 右侧「ACT 预览」视图与事件日志、真实编辑器时钟驱动（<c>EditorApplication.update</c>）、Play 模式交接与退出后恢复。
    /// 真正的状态机/内核驱动在 <see cref="ActPreviewController"/>（不依赖 VisualElement，可自动化测试）；这里只做绑定。
    /// </summary>
    public sealed partial class ActEditorWindow
    {
        private const string PreviewLoopSessionKey = "UFlow.ActEditor.Preview.Loop";
        private const string PreviewSpeedSessionKey = "UFlow.ActEditor.Preview.Speed";

        private ActPreviewController _preview;
        private ActPreviewView _previewView;
        private ObjectField _previewTargetField;
        private Button _previewRefreshCloneButton;
        private Button _previewClearTargetButton;
        private Button _previewPlayButton;
        private Button _previewPauseButton;
        private Button _previewStopButton;
        private Button _previewPlayModeButton;
        private Toggle _previewLoopToggle;
        private FloatField _previewSpeedField;
        private Toggle _previewAutoExitToggle;
        private Label _previewTimeLabel;
        private Label _previewStatusLabel;
        private Label _previewSceneLabel;
        private ScrollView _previewLogScroll;
        private Label _previewLogCountLabel;
        private Button _previewClearLogButton;
        private int _syncedPreviewLogVersion = -1;

        private bool _previewClockAttached;
        private double _lastPreviewClock;
        private bool _previewPlayRequested;
        private bool _previewSuspendedForPlay;
        private bool _previewRestorePending;
        private bool _previewRefreshing;
        private int _syncedPreviewProblemHash = int.MinValue;

        // ------------------------------------------------------------------ 生命周期接线

        private void EnsurePreviewController()
        {
            if (_preview != null)
            {
                return;
            }

            _preview = new ActPreviewController();
            _preview.SetLoop(SessionState.GetBool(PreviewLoopSessionKey, false));
            _preview.SetSpeed(SessionState.GetFloat(PreviewSpeedSessionKey, 1f));
            _preview.Changed += OnPreviewChanged;
            _preview.TextureChanged += OnPreviewTextureChanged;
            _preview.EnsurePreviewScene();
        }

        private void AttachPreviewClock()
        {
            if (_previewClockAttached)
            {
                return;
            }

            _previewClockAttached = true;
            _lastPreviewClock = EditorApplication.timeSinceStartup;
            EditorApplication.update += OnEditorUpdate;
        }

        private void DetachPreviewClock()
        {
            if (!_previewClockAttached)
            {
                return;
            }

            _previewClockAttached = false;
            EditorApplication.update -= OnEditorUpdate;
        }

        private void OnEditorUpdate()
        {
            if (_preview == null)
            {
                return;
            }

            var now = EditorApplication.timeSinceStartup;
            var delta = _lastPreviewClock <= 0.0 ? 0f : (float)(now - _lastPreviewClock);
            _lastPreviewClock = now;
            if (delta < 0f || delta > 0.5f || float.IsNaN(delta))
            {
                delta = 0f;
            }

            _preview.EditorUpdate(delta);
            _preview.RenderIfNeeded();
            if (_previewView != null && !ReferenceEquals(_previewView.Texture, _preview.Texture))
            {
                _previewView.SetTexture(_preview.Texture);
            }

            // Play 域：等 Application.isPlaying 后由控制器启动隔离宿主；启动完成后重新绑定纹理/UI。
            if (_preview.IsPlayDomain)
            {
                RefreshPreviewControls();
            }
        }

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                // 进入 Play 未发生域重载时（窗口 OnEnable 不会重跑）：把已挂起的 EditMode 控制器切换为 Play 域并重新接上时钟。
                if (_preview != null && !_preview.IsPlayDomain)
                {
                    _preview.PlayOwnerId = GetInstanceID();
                    _preview.BeginPlayDomain();
                    AttachPreviewClock();
                }

                return;
            }

            if (change == PlayModeStateChange.EnteredEditMode)
            {
                if (_previewSuspendedForPlay || (_preview != null && _preview.IsPlayDomain))
                {
                    RestoreWindowAfterPlayPreview();
                }

                return;
            }

            if (change == PlayModeStateChange.ExitingPlayMode)
            {
                if (_preview != null && _preview.IsPlayDomain)
                {
                    _preview.StopPlayHostForExit();
                }
            }
        }

        /// <summary>
        /// 退出 Play 回到恢复的 EditMode 域后：重新接上被 OnDisable 拆掉的会话/事件，按交接恢复隔离预览、重建 UI 与时间轴，
        /// 回到时间 0 的干净 EditMode 预览。仅由 EnteredEditMode 在有挂起时调用。
        /// </summary>
        private void RestoreWindowAfterPlayPreview()
        {
            _previewSuspendedForPlay = false;
            _previewPlayRequested = false;
            _previewRestorePending = false;
            var ownerId = GetInstanceID();

            // 恢复域里 OnEnable 不会再被调用：把 OnDisable 拆掉的订阅与编辑期会话接回来。
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            Undo.undoRedoPerformed += OnUndoRedoPerformed;

            if (_preview == null)
            {
                EnsurePreviewController();
            }

            EnsureSession();
            RestoreTimelineViewState();
            RestoreWindowState();

            if (_preview != null)
            {
                _preview.RestoreAfterPlay(ownerId);
            }

            ActPreviewHandoff.ClearAll(ownerId);
            BuildUi();
            _playheadTime = 0f;
            _syncedPreviewLogVersion = -1;
            RefreshAll();
            RefreshPreviewControls();
            AttachPreviewClock();
        }

        /// <summary>窗口 OnDisable 中的预览清理：按当前是否进入 Play / 关闭窗口分别挂起或释放。</summary>
        private void CleanupPreviewOnDisable()
        {
            DetachPreviewClock();

            if (_preview == null)
            {
                return;
            }

            if (_preview.IsPlayDomain || Application.isPlaying)
            {
                // Play 域窗口关闭：释放宿主并清除本窗口交接；退出 Play 由 Unity 完成。
                _preview.Changed -= OnPreviewChanged;
                _preview.TextureChanged -= OnPreviewTextureChanged;
                _preview.Dispose();
                _preview = null;
                ActPreviewHandoff.ClearAll(GetInstanceID());
                EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
                return;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                // 正在进入 Play：挂起 EditMode 预览（保留控制器对象与交接，退出 Play 后由恢复的域重建）。
                _preview.SuspendForPlay(GetInstanceID());
                _previewSuspendedForPlay = true;
                _previewClockAttached = false;
                _syncedPreviewLogVersion = -1;
                return;
            }

            // 正常关窗 / 脚本编译重载：彻底释放预览场景、克隆、RT 与订阅。
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            _preview.Changed -= OnPreviewChanged;
            _preview.TextureChanged -= OnPreviewTextureChanged;
            _preview.Dispose();
            _preview = null;
            _previewView = null;
        }

        private void OnPreviewDestroy()
        {
            DetachPreviewClock();
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            if (_preview != null)
            {
                _preview.Changed -= OnPreviewChanged;
                _preview.TextureChanged -= OnPreviewTextureChanged;
                _preview.Dispose();
                _preview = null;
            }

            if (!Application.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                ActPreviewHandoff.ClearAll(GetInstanceID());
            }
        }

        private void OnPreviewChanged()
        {
            if (_preview == null || _previewRefreshing)
            {
                return;
            }

            _previewRefreshing = true;
            try
            {
                SyncPlayheadFromPreview();
                var problemHash = ComputePreviewProblemHash(_preview);
                if (problemHash != _syncedPreviewProblemHash)
                {
                    _syncedPreviewProblemHash = problemHash;
                    // 预览会话新发现了问题（带目标校验 Error、资源加载失败、运行期被禁用节点）：合并到窗口校验列表，
                    // 让时间轴红标、校验摘要与属性面板同步显示。
                    RefreshValidation();
                }

                RefreshPreviewControls();
                if (_preview.LogVersion != _syncedPreviewLogVersion)
                {
                    RefreshPreviewLog();
                }

                if (_previewView != null && !ReferenceEquals(_previewView.Texture, _preview.Texture))
                {
                    _previewView.SetTexture(_preview.Texture);
                }
            }
            finally
            {
                _previewRefreshing = false;
            }
        }

        /// <summary>预览会话问题列表的廉价摘要：问题数量/定位/文案变化时哈希改变（不分配）。</summary>
        private static int ComputePreviewProblemHash(ActPreviewController preview)
        {
            if (preview == null)
            {
                return 0;
            }

            var problems = preview.Problems;
            var hash = 17;
            hash = hash * 31 + problems.Count;
            for (var i = 0; i < problems.Count; i++)
            {
                var problem = problems[i];
                hash = hash * 31 + problem.TrackIndex;
                hash = hash * 31 + problem.NodeIndex;
                hash = hash * 31 + (int)problem.Scope;
                hash = hash * 31 + (int)problem.Severity;
                hash = hash * 31 + (problem.Message == null ? 0 : problem.Message.GetHashCode());
            }

            return hash;
        }

        private void OnPreviewTextureChanged()
        {
            if (_previewView != null && _preview != null)
            {
                _previewView.SetTexture(_preview.Texture);
            }
        }

        private void OnPreviewViewResized(int width, int height)
        {
            if (_preview == null)
            {
                return;
            }

            var texture = _preview.EnsureRenderTexture(width, height);
            if (_previewView != null)
            {
                _previewView.SetTexture(texture);
                _previewView.MarkDirtyRepaint();
            }

            _preview.RenderIfNeeded();
        }

        private void SyncPlayheadFromPreview()
        {
            if (_preview == null || _timelineCanvas == null)
            {
                return;
            }

            var time = _preview.Time;
            if (float.IsNaN(time) || Mathf.Abs(time - _playheadTime) < 1e-4f)
            {
                return;
            }

            _playheadTime = time;
            _timelineCanvas.PlayheadTime = time;
            _timelineCanvas.Refresh();
            if (_rulerCanvas != null)
            {
                _rulerCanvas.PlayheadTime = time;
                _rulerCanvas.Refresh();
            }

            UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
        }

        /// <summary>
        /// 把当前打开的 Act 同步给预览控制器：切换 Act 时先停旧会话、清日志、时间 0、释放旧资源，再按新资产校验；
        /// 同一 Act 且数据/校验变化时通知控制器安全重建（保持当前时间 Seek 或回到初始态）。只在 EditMode 预览域生效。
        /// </summary>
        private void SyncPreviewAsset()
        {
            if (_preview == null || _preview.IsPlayDomain || _preview.IsSuspendedForPlay)
            {
                return;
            }

            var asset = _session == null ? null : _session.CurrentAsset;
            if (!ReferenceEquals(_preview.Asset, asset) || asset == null || _preview.Asset == null)
            {
                _preview.SetAsset(asset);
            }
            else
            {
                _preview.NotifyAssetEdited(asset);
            }

            // 切换 Act 时预览时间归 0，时间轴播放头与读数同步。
            if (_preview.Time <= 1e-4f && _playheadTime > 1e-4f)
            {
                _playheadTime = 0f;
                if (_timelineCanvas != null)
                {
                    _timelineCanvas.PlayheadTime = 0f;
                    _timelineCanvas.Refresh();
                }

                if (_rulerCanvas != null)
                {
                    _rulerCanvas.PlayheadTime = 0f;
                    _rulerCanvas.Refresh();
                }

                UpdatePlayheadLabel(asset == null ? 0f : asset.Duration);
            }
        }

        // ------------------------------------------------------------------ 工具条：预览控制

        private VisualElement BuildPreviewBar()
        {
            var bar = new VisualElement();
            bar.name = "ActPreviewBar";
            bar.style.flexShrink = 0f;
            bar.style.marginBottom = 6f;
            bar.style.paddingLeft = 10f;
            bar.style.paddingRight = 10f;
            bar.style.paddingTop = 5f;
            bar.style.paddingBottom = 5f;
            bar.style.backgroundColor = PanelColor;
            bar.style.borderTopLeftRadius = 4f;
            bar.style.borderTopRightRadius = 4f;
            bar.style.borderBottomLeftRadius = 4f;
            bar.style.borderBottomRightRadius = 4f;
            AddBorder(bar, SeparatorColor);

            var row = new VisualElement();
            row.name = "ActPreviewBarRow";
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.flexWrap = Wrap.Wrap;
            bar.Add(row);

            var heading = new Label("预览");
            heading.style.fontSize = 11f;
            heading.style.letterSpacing = 1f;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.color = AccentColor;
            heading.style.marginRight = 8f;
            row.Add(heading);

            _previewTargetField = new ObjectField("预览目标")
            {
                name = "ActPreviewTargetField",
                objectType = typeof(GameObject),
                allowSceneObjects = true,
                tooltip = "预览目标：当前工作场景中的 GameObject 或 Prefab 资产。只会把它克隆进隔离的 Act 预览场景，不会写入/弄脏工作场景。"
            };
            _previewTargetField.style.marginLeft = 0f;
            _previewTargetField.style.marginRight = 6f;
            _previewTargetField.style.marginTop = 0f;
            _previewTargetField.style.marginBottom = 0f;
            _previewTargetField.style.width = 210f;
            _previewTargetField.labelElement.style.minWidth = 52f;
            _previewTargetField.labelElement.style.fontSize = 10f;
            _previewTargetField.RegisterValueChangedCallback(OnPreviewTargetChanged);
            row.Add(_previewTargetField);

            _previewRefreshCloneButton = new Button(OnPreviewRefreshCloneClicked)
            {
                text = "刷新克隆", name = "ActPreviewRefreshCloneButton",
                tooltip = "按源重新克隆（重新采样源的最新状态），并回到时间 0 的初始预览。"
            };
            StylePreviewButton(_previewRefreshCloneButton);
            row.Add(_previewRefreshCloneButton);

            _previewClearTargetButton = new Button(OnPreviewClearTargetClicked)
            {
                text = "清除目标", name = "ActPreviewClearTargetButton",
                tooltip = "清除预览目标并销毁预览克隆（不影响源对象）。"
            };
            StylePreviewButton(_previewClearTargetButton);
            row.Add(_previewClearTargetButton);

            AddPreviewSeparator(row);

            _previewPlayButton = new Button(OnPreviewPlayClicked)
            {
                text = "▶ 播放", name = "ActPreviewPlayButton",
                tooltip = "播放/继续：空闲时从时间 0 开始；暂停时从当前时间继续。"
            };
            StylePreviewButton(_previewPlayButton);
            row.Add(_previewPlayButton);

            _previewPauseButton = new Button(OnPreviewPauseClicked)
            {
                text = "⏸ 暂停", name = "ActPreviewPauseButton",
                tooltip = "暂停自动推进；时间停在当前时刻，可拖动播放头擦洗或继续播放。"
            };
            StylePreviewButton(_previewPauseButton);
            row.Add(_previewPauseButton);

            _previewStopButton = new Button(OnPreviewStopClicked)
            {
                text = "⏹ 停止", name = "ActPreviewStopButton",
                tooltip = "停止并回到时间 0，重建克隆恢复到初始状态，清空本轮事件日志。"
            };
            StylePreviewButton(_previewStopButton);
            row.Add(_previewStopButton);

            _previewLoopToggle = new Toggle("循环") { name = "ActPreviewLoopToggle", value = SessionState.GetBool(PreviewLoopSessionKey, false) };
            _previewLoopToggle.tooltip = "循环播放：到总时长后回到 0 开始下一轮（每轮事件键重新触发、数值/Transform 回到轮初基准）。";
            _previewLoopToggle.style.marginLeft = 4f;
            _previewLoopToggle.style.marginRight = 2f;
            _previewLoopToggle.style.marginTop = 0f;
            _previewLoopToggle.style.marginBottom = 0f;
            _previewLoopToggle.style.fontSize = 10f;
            _previewLoopToggle.RegisterValueChangedCallback(OnPreviewLoopChanged);
            row.Add(_previewLoopToggle);

            var speedCaption = new Label("速度");
            speedCaption.style.fontSize = 10f;
            speedCaption.style.color = MutedColor;
            speedCaption.style.marginLeft = 4f;
            speedCaption.style.marginRight = 2f;
            row.Add(speedCaption);

            _previewSpeedField = new FloatField { name = "ActPreviewSpeedField", value = SessionState.GetFloat(PreviewSpeedSessionKey, 1f), isDelayed = true };
            _previewSpeedField.tooltip = "播放速度倍率（0.1–8）：只缩放时间步长，不改变节点区间与动画/特效的时长拉伸率。回车提交。";
            _previewSpeedField.style.width = 52f;
            _previewSpeedField.style.marginLeft = 0f;
            _previewSpeedField.style.marginRight = 6f;
            _previewSpeedField.style.marginTop = 0f;
            _previewSpeedField.style.marginBottom = 0f;
            _previewSpeedField.style.fontSize = 10f;
            _previewSpeedField.RegisterValueChangedCallback(OnPreviewSpeedChanged);
            row.Add(_previewSpeedField);

            _previewTimeLabel = new Label("0.00 / 0.00 s");
            _previewTimeLabel.name = "ActPreviewTimeLabel";
            _previewTimeLabel.style.fontSize = 11f;
            _previewTimeLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            _previewTimeLabel.style.color = TitleColor;
            _previewTimeLabel.style.marginLeft = 2f;
            _previewTimeLabel.style.marginRight = 8f;
            row.Add(_previewTimeLabel);

            _previewPlayModeButton = new Button(OnPreviewPlayModeClicked)
            {
                text = "🎮 Play 模式预览", name = "ActPreviewPlayModeButton",
                tooltip = "进入隔离 Play 模式：在临时运行时场景里克隆源对象并真实执行全部节点（含音效、粒子、2D/3D 受力）；不写入持久资产与工作场景。"
            };
            StylePreviewButton(_previewPlayModeButton);
            _previewPlayModeButton.style.color = new Color(0.7f, 0.92f, 1f, 1f);
            _previewPlayModeButton.style.borderTopColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            _previewPlayModeButton.style.borderBottomColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            _previewPlayModeButton.style.borderLeftColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            _previewPlayModeButton.style.borderRightColor = new Color(0.35f, 0.6f, 0.8f, 0.9f);
            row.Add(_previewPlayModeButton);

            _previewAutoExitToggle = new Toggle("播完自动退出") { name = "ActPreviewAutoExitToggle", value = false };
            _previewAutoExitToggle.tooltip = "Play 模式预览中：非循环 Act 自然播完后自动退出 Play 回到 EditMode 预览。";
            _previewAutoExitToggle.style.marginLeft = 6f;
            _previewAutoExitToggle.style.marginTop = 0f;
            _previewAutoExitToggle.style.marginBottom = 0f;
            _previewAutoExitToggle.style.fontSize = 10f;
            _previewAutoExitToggle.style.display = DisplayStyle.None;
            _previewAutoExitToggle.RegisterValueChangedCallback(OnPreviewAutoExitChanged);
            row.Add(_previewAutoExitToggle);

            _previewStatusLabel = new Label();
            _previewStatusLabel.name = "ActPreviewStatusLabel";
            _previewStatusLabel.style.fontSize = 10f;
            _previewStatusLabel.style.color = MutedColor;
            _previewStatusLabel.style.whiteSpace = WhiteSpace.Normal;
            _previewStatusLabel.style.marginTop = 3f;
            _previewStatusLabel.style.minHeight = 13f;
            bar.Add(_previewStatusLabel);

            return bar;
        }

        private static void StylePreviewButton(Button button)
        {
            button.style.fontSize = 10.5f;
            button.style.marginLeft = 0f;
            button.style.marginRight = 3f;
            button.style.marginTop = 0f;
            button.style.marginBottom = 0f;
            button.style.paddingLeft = 7f;
            button.style.paddingRight = 7f;
            button.style.paddingTop = 3f;
            button.style.paddingBottom = 3f;
            button.style.borderTopWidth = 1f;
            button.style.borderBottomWidth = 1f;
            button.style.borderLeftWidth = 1f;
            button.style.borderRightWidth = 1f;
            button.style.borderTopColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderBottomColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderLeftColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderRightColor = new Color(0.32f, 0.36f, 0.42f, 0.8f);
            button.style.borderTopLeftRadius = 3f;
            button.style.borderTopRightRadius = 3f;
            button.style.borderBottomLeftRadius = 3f;
            button.style.borderBottomRightRadius = 3f;
        }

        private static void AddPreviewSeparator(VisualElement row)
        {
            var separator = new VisualElement();
            separator.style.width = 1f;
            separator.style.height = 18f;
            separator.style.backgroundColor = SeparatorColor;
            separator.style.marginLeft = 4f;
            separator.style.marginRight = 6f;
            row.Add(separator);
        }

        // ------------------------------------------------------------------ 右侧：预览视图 + 事件日志

        private VisualElement BuildPreviewPanel()
        {
            var panel = new VisualElement();
            panel.name = "ActPreviewPanel";
            panel.style.flexShrink = 0f;
            panel.style.flexDirection = FlexDirection.Column;
            panel.style.marginBottom = 8f;
            panel.style.paddingLeft = 10f;
            panel.style.paddingRight = 10f;
            panel.style.paddingTop = 8f;
            panel.style.paddingBottom = 8f;
            panel.style.backgroundColor = PanelColor;
            panel.style.borderTopLeftRadius = 4f;
            panel.style.borderTopRightRadius = 4f;
            panel.style.borderBottomLeftRadius = 4f;
            panel.style.borderBottomRightRadius = 4f;
            AddBorder(panel, SeparatorColor);

            var header = new VisualElement();
            header.name = "ActPreviewPanelHeader";
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.marginBottom = 5f;
            var heading = new Label("ACT 预览");
            heading.style.fontSize = 11f;
            heading.style.letterSpacing = 1f;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.color = MutedColor;
            header.Add(heading);
            var spacer = new VisualElement();
            spacer.style.flexGrow = 1f;
            header.Add(spacer);
            _previewSceneLabel = new Label("隔离场景：Act Preview");
            _previewSceneLabel.name = "ActPreviewSceneLabel";
            _previewSceneLabel.style.fontSize = 9.5f;
            _previewSceneLabel.style.color = AccentColor;
            _previewSceneLabel.style.overflow = Overflow.Hidden;
            _previewSceneLabel.style.textOverflow = TextOverflow.Ellipsis;
            _previewSceneLabel.tooltip = "预览只发生在独立的 Unity 预览场景「Act Preview」里的克隆上：不可保存、不进 Build、不修改/弄脏工作场景。";
            header.Add(_previewSceneLabel);
            panel.Add(header);

            _previewView = new ActPreviewView();
            _previewView.name = "ActPreviewView";
            _previewView.style.height = 176f;
            _previewView.style.flexGrow = 0f;
            _previewView.Resized += OnPreviewViewResized;
            panel.Add(_previewView);

            var logHeader = new VisualElement();
            logHeader.name = "ActPreviewLogHeader";
            logHeader.style.flexDirection = FlexDirection.Row;
            logHeader.style.alignItems = Align.Center;
            logHeader.style.marginTop = 6f;
            logHeader.style.marginBottom = 3f;
            var logHeading = new Label("预览事件日志");
            logHeading.style.fontSize = 10f;
            logHeading.style.color = MutedColor;
            logHeading.style.letterSpacing = 0.5f;
            logHeader.Add(logHeading);
            _previewLogCountLabel = new Label("0 条");
            _previewLogCountLabel.name = "ActPreviewLogCountLabel";
            _previewLogCountLabel.style.fontSize = 9.5f;
            _previewLogCountLabel.style.color = MutedColor;
            _previewLogCountLabel.style.marginLeft = 6f;
            logHeader.Add(_previewLogCountLabel);
            var logSpacer = new VisualElement();
            logSpacer.style.flexGrow = 1f;
            logHeader.Add(logSpacer);
            _previewClearLogButton = new Button(OnPreviewClearLogClicked) { text = "清空", name = "ActPreviewClearLogButton", tooltip = "清空可见预览事件日志（不影响 Act 数据）" };
            StylePreviewButton(_previewClearLogButton);
            _previewClearLogButton.style.marginRight = 0f;
            logHeader.Add(_previewClearLogButton);
            panel.Add(logHeader);

            _previewLogScroll = new ScrollView(ScrollViewMode.Vertical);
            _previewLogScroll.name = "ActPreviewLogList";
            _previewLogScroll.style.minHeight = 44f;
            _previewLogScroll.style.maxHeight = 112f;
            _previewLogScroll.style.backgroundColor = ListColor;
            _previewLogScroll.style.borderTopLeftRadius = 3f;
            _previewLogScroll.style.borderTopRightRadius = 3f;
            _previewLogScroll.style.borderBottomLeftRadius = 3f;
            _previewLogScroll.style.borderBottomRightRadius = 3f;
            AddBorder(_previewLogScroll, new Color(0.27f, 0.3f, 0.35f, 0.7f));
            _previewLogScroll.style.paddingLeft = 4f;
            _previewLogScroll.style.paddingRight = 4f;
            _previewLogScroll.style.paddingTop = 3f;
            _previewLogScroll.style.paddingBottom = 3f;
            _previewLogScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            panel.Add(_previewLogScroll);

            return panel;
        }

        private void RefreshPreviewLog()
        {
            if (_previewLogScroll == null || _preview == null)
            {
                return;
            }

            _syncedPreviewLogVersion = _preview.LogVersion;
            var content = _previewLogScroll.contentContainer;
            content.Clear();
            var events = _preview.Events;
            if (_previewLogCountLabel != null)
            {
                _previewLogCountLabel.text = events.Count + " 条";
            }

            if (events.Count == 0)
            {
                var empty = new Label("尚无事件。播放推进或拖动播放头越过事件键时在此记录（预览日志不调用业务订阅者）。");
                empty.name = "ActPreviewLogEmpty";
                empty.style.fontSize = 9.5f;
                empty.style.color = MutedColor;
                empty.style.whiteSpace = WhiteSpace.Normal;
                empty.style.paddingLeft = 4f;
                empty.style.paddingRight = 4f;
                empty.style.paddingTop = 4f;
                empty.style.paddingBottom = 4f;
                content.Add(empty);
                return;
            }

            var start = Mathf.Max(0, events.Count - 60);
            for (var i = start; i < events.Count; i++)
            {
                var entry = events[i];
                var row = new Label(entry.FormatLine());
                row.name = "ActPreviewLogRow_" + i;
                row.style.fontSize = 9.5f;
                row.style.whiteSpace = WhiteSpace.Normal;
                row.style.paddingLeft = 4f;
                row.style.paddingRight = 4f;
                row.style.paddingTop = 1f;
                row.style.paddingBottom = 1f;
                if (entry.FromScrub)
                {
                    row.style.color = entry.Reverse ? new Color(0.78f, 0.7f, 1f, 1f) : AccentColor;
                }
                else
                {
                    row.style.color = entry.Phase == ActEventPhase.Enter ? SuccessColor : WarningColor;
                }

                row.tooltip = "节点 id：" + entry.NodeId + "；事件键：" + entry.Key;
                content.Add(row);
            }

            _previewLogScroll.scrollOffset = new Vector2(0f, float.MaxValue);
        }

        // ------------------------------------------------------------------ 预览控制事件

        private void OnPreviewTargetChanged(ChangeEvent<UnityEngine.Object> evt)
        {
            if (_preview == null || _preview.IsPlayDomain || _preview.IsSuspendedForPlay)
            {
                return;
            }

            var go = evt.newValue as GameObject;
            if (_preview.SetSource(go))
            {
                if (go != null)
                {
                    ShowFeedback("预览目标已选定：" + go.name + "（克隆到隔离预览场景「Act Preview」，源对象不会被写入）", false);
                }
                else
                {
                    ShowFeedback("已清除预览目标。", false);
                }
            }
            else
            {
                ShowFeedback("无法选择预览目标：" + (_preview.LastActionMessage ?? "只能是工作场景中的 GameObject 或 Prefab 资产。"), true);
                _previewTargetField.SetValueWithoutNotify(_preview.Source);
            }

            _playheadTime = 0f;
            RefreshPreviewControls();
            SyncPlayheadFromPreview();
        }

        private void OnPreviewRefreshCloneClicked()
        {
            if (_preview == null)
            {
                return;
            }

            if (_preview.RefreshClone())
            {
                ShowFeedback("已重新克隆预览目标（重新采样源的最新状态），时间归 0。", false);
            }
            else
            {
                ShowFeedback("刷新克隆失败：" + (_preview.LastActionMessage ?? "未选择预览目标。"), true);
            }

            _playheadTime = 0f;
            RefreshPreviewControls();
        }

        private void OnPreviewClearTargetClicked()
        {
            if (_preview == null)
            {
                return;
            }

            _preview.SetSource(null);
            _previewTargetField.SetValueWithoutNotify(null);
            ShowFeedback("已清除预览目标（源对象不受影响）。", false);
            _playheadTime = 0f;
            RefreshPreviewControls();
        }

        private void OnPreviewPlayClicked()
        {
            if (_preview == null)
            {
                return;
            }

            if (_preview.Play())
            {
                ShowTimelineFeedback(_preview.State == ActPreviewState.Preparing
                    ? "预览：正在加载资源（Preparing）…"
                    : "预览开始/继续：播放只影响隔离预览场景「Act Preview」里的克隆。", false);
            }
            else
            {
                var reason = _preview.LastActionMessage ?? _preview.GateReason ?? "无法预览。";
                ShowFeedback("无法预览：" + reason, true);
                ShowTimelineFeedback("无法预览：" + reason, true);
            }

            RefreshPreviewControls();
        }

        private void OnPreviewPauseClicked()
        {
            if (_preview == null)
            {
                return;
            }

            _preview.Pause();
            RefreshPreviewControls();
        }

        private void OnPreviewStopClicked()
        {
            if (_preview == null)
            {
                return;
            }

            _preview.Stop();
            _playheadTime = 0f;
            if (_timelineCanvas != null)
            {
                _timelineCanvas.PlayheadTime = 0f;
                _timelineCanvas.Refresh();
            }

            if (_rulerCanvas != null)
            {
                _rulerCanvas.PlayheadTime = 0f;
                _rulerCanvas.Refresh();
            }

            UpdatePlayheadLabel(_session != null && _session.CurrentAsset != null ? _session.CurrentAsset.Duration : 0f);
            RefreshPreviewControls();
        }

        private void OnPreviewLoopChanged(ChangeEvent<bool> evt)
        {
            SessionState.SetBool(PreviewLoopSessionKey, evt.newValue);
            _preview?.SetLoop(evt.newValue);
        }

        private void OnPreviewSpeedChanged(ChangeEvent<float> evt)
        {
            if (_preview == null)
            {
                return;
            }

            _preview.SetSpeed(evt.newValue);
            var applied = _preview.Speed;
            if (_previewSpeedField != null && Mathf.Abs(_previewSpeedField.value - applied) > 1e-4f)
            {
                _previewSpeedField.SetValueWithoutNotify(applied);
            }

            SessionState.SetFloat(PreviewSpeedSessionKey, applied);
        }

        private void OnPreviewAutoExitChanged(ChangeEvent<bool> evt)
        {
            if (_preview != null)
            {
                _preview.AutoExitPlayPreviewOnComplete = evt.newValue;
            }
        }

        private void OnPreviewPlayModeClicked()
        {
            if (_preview == null)
            {
                return;
            }

            if (_preview.IsPlayDomain || Application.isPlaying)
            {
                _preview.ExitPlayMode();
                return;
            }

            if (!_preview.CanEnterPlayModePreview(out var reason))
            {
                ShowFeedback("无法进入 Play 模式预览：" + reason, true);
                ShowTimelineFeedback("无法进入 Play 模式预览：" + reason, true);
                RefreshPreviewControls();
                return;
            }

            var ownerId = GetInstanceID();
            _preview.CapturePlayModeHandoff(ownerId, true);
            _previewPlayRequested = true;
            _previewSuspendedForPlay = true;
            ShowFeedback("正在进入 Play 模式隔离预览…（在临时运行时场景中克隆源对象并真实执行全部节点）", false);
            ShowTimelineFeedback("正在进入 Play 模式隔离预览…", false);
            EditorApplication.EnterPlaymode();
        }

        private void OnPreviewClearLogClicked()
        {
            _preview?.ClearEventLog();
            RefreshPreviewLog();
        }

        // ------------------------------------------------------------------ 预览 UI 同步

        private void RefreshPreviewGate()
        {
            RefreshPreviewControls();
        }

        private static bool AssetHasPlayModeOnlyNodes(ActAsset asset)
        {
            if (asset == null || asset.tracks == null)
            {
                return false;
            }

            for (var t = 0; t < asset.tracks.Count; t++)
            {
                var track = asset.tracks[t];
                if (track == null || track.nodes == null)
                {
                    continue;
                }

                for (var n = 0; n < track.nodes.Count; n++)
                {
                    if (ActNodeRegistry.IsPlayModeOnly(track.nodes[n]))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void RefreshPreviewControls()
        {
            if (_previewStatusLabel == null || _preview == null)
            {
                return;
            }

            var preview = _preview;
            var playDomain = preview.IsPlayDomain;
            var suspended = preview.IsSuspendedForPlay;
            var gate = preview.GateReason;

            if (_previewTimeLabel != null)
            {
                var time = preview.Time;
                var duration = preview.Duration;
                _previewTimeLabel.text = time.ToString("0.00", CultureInfo.InvariantCulture) + " / " +
                                         duration.ToString("0.00", CultureInfo.InvariantCulture) + " s";
                _previewTimeLabel.tooltip = "当前时间 / 总时长（秒）；拖动时间轴刻度尺或点击空白可即时擦洗当前克隆。";
            }

            if (_previewTargetField != null)
            {
                var source = preview.Source;
                if (!ReferenceEquals(_previewTargetField.value, source))
                {
                    _previewTargetField.SetValueWithoutNotify(source);
                }

                _previewTargetField.SetEnabled(!playDomain && !suspended);
            }

            var hasSource = preview.Source != null && preview.Clone != null;
            var playDomainReady = playDomain && preview.PlayHost != null && preview.PlayHost.Succeeded;
            _previewRefreshCloneButton?.SetEnabled(!playDomain && !suspended && preview.Source != null);
            _previewClearTargetButton?.SetEnabled(!playDomain && !suspended && preview.Source != null);
            _previewLoopToggle?.SetEnabled(!playDomain && !suspended);
            _previewSpeedField?.SetEnabled(!playDomain && !suspended);

            var playEnabled = !suspended && preview.Asset != null &&
                              ((!playDomain && preview.CanPreview &&
                                (preview.State == ActPreviewState.Idle || preview.State == ActPreviewState.Paused) && hasSource) ||
                               (playDomainReady &&
                                (preview.State == ActPreviewState.Paused || preview.State == ActPreviewState.Idle)));
            _previewPlayButton?.SetEnabled(playEnabled);
            _previewPauseButton?.SetEnabled(!suspended && preview.State == ActPreviewState.Playing &&
                                            (!playDomain || playDomainReady));
            _previewStopButton?.SetEnabled(!playDomain && !suspended && preview.Asset != null && (hasSource || preview.Time > 0f || preview.State != ActPreviewState.Idle));

            if (_previewPlayButton != null)
            {
                if (playEnabled)
                {
                    _previewPlayButton.tooltip = playDomainReady
                        ? "Play 模式预览：暂停时从当前时间继续；播完后重新开始一轮（新克隆）。"
                        : "播放/继续：空闲时从时间 0 开始；暂停时从当前时间继续。";
                }
                else
                {
                    _previewPlayButton.tooltip = "无法播放：" + (gate ?? preview.LastActionMessage ?? "请先打开 Act 并选择预览目标。");
                }
            }

            if (_previewPlayModeButton != null)
            {
                if (playDomain)
                {
                    _previewPlayModeButton.text = "⏹ 退出 Play 模式";
                    _previewPlayModeButton.SetEnabled(true);
                    _previewPlayModeButton.tooltip = "退出 Play 模式，回到 EditMode 隔离预览（临时运行时场景/克隆由 Unity 退出 Play 清理并恢复）。";
                }
                else
                {
                    _previewPlayModeButton.text = "🎮 Play 模式预览";
                    var canPlay = !suspended && preview.CanEnterPlayModePreview(out var enterReason);
                    _previewPlayModeButton.SetEnabled(canPlay);
                    _previewPlayModeButton.tooltip = canPlay
                        ? "进入隔离 Play 模式：在临时运行时场景里克隆源对象并真实执行全部节点（含音效、粒子、2D/3D 受力）；不写入持久资产与工作场景。"
                        : "无法进入 Play 模式预览：" + (preview.CanEnterPlayModePreview(out var why) ? "" : why);
                }
            }

            if (_previewAutoExitToggle != null)
            {
                _previewAutoExitToggle.style.display = playDomain ? DisplayStyle.Flex : DisplayStyle.None;
                _previewAutoExitToggle.SetValueWithoutNotify(preview.AutoExitPlayPreviewOnComplete);
            }

            // 状态文案（Error 禁播原因/引导/播放中/Play 域状态）。
            string status;
            Color statusColor;
            if (playDomain)
            {
                if (!preview.PlayPreviewRequested)
                {
                    status = "⏸ 已进入普通 Play 模式（未请求 Play 模式预览）· 预览已挂起；退出 Play 后自动恢复 EditMode 隔离预览。";
                    statusColor = WarningColor;
                }
                else if (preview.PlayHostFailed || preview.PlayHost != null && preview.State == ActPreviewState.Error)
                {
                    status = "✗ Play 模式预览失败：" + (preview.PlayError ?? preview.ErrorReason ?? "未知原因");
                    statusColor = DangerColor;
                }
                else if (preview.IsWaitingForPlayDomainStart)
                {
                    status = "⏳ 正在进入 Play 模式隔离预览…";
                    statusColor = WarningColor;
                }
                else if (preview.State == ActPreviewState.Paused)
                {
                    status = "⏸ Play 模式预览已暂停 · 时间 " + preview.Time.ToString("0.00", CultureInfo.InvariantCulture) +
                             " s · 可拖动播放头擦洗，或点「▶ 播放」继续真实 Runner";
                    statusColor = WarningColor;
                }
                else if (preview.PlayCompleted || preview.State == ActPreviewState.Idle)
                {
                    status = "✓ Play 模式预览已完成（非循环）· 时间 " + preview.Time.ToString("0.00", CultureInfo.InvariantCulture) +
                             " s · 点击「退出 Play 模式」返回 EditMode 预览";
                    statusColor = SuccessColor;
                }
                else
                {
                    status = "🎮 Play 模式隔离预览运行中 · 真实运行时（AudioSource / ParticleSystem / Rigidbody / 2D 物理全部真实执行）· 临时场景 " +
                             (preview.PlayHost != null ? preview.PlayHost.SceneName : "") + " · 状态 " + preview.State;
                    statusColor = AccentColor;
                }
            }
            else if (preview.State == ActPreviewState.Error)
            {
                status = preview.Guidance ?? ("✗ 预览已禁用：" + (preview.ErrorReason ?? gate ?? "未知 Error"));
                statusColor = DangerColor;
            }
            else if (preview.Asset == null)
            {
                status = preview.Guidance ?? "未打开 Act。";
                statusColor = MutedColor;
            }
            else if (!hasSource)
            {
                status = preview.Guidance ?? "未选择预览目标。";
                statusColor = WarningColor;
            }
            else if (preview.State == ActPreviewState.Preparing)
            {
                status = "⏳ 正在加载资源（Preparing）… 就绪后才开始计时；可停止或等待。";
                statusColor = WarningColor;
            }
            else if (preview.State == ActPreviewState.Playing)
            {
                status = "▶ 播放中 · 真实编辑器时钟 · 隔离预览场景「Act Preview」· 克隆 " + preview.Clone.name +
                         "（源对象从不被写入）" + (AssetHasPlayModeOnlyNodes(preview.Asset) ? " · 含「需 Play 模式预览」节点：EditMode 下只校验不执行" : "");
                statusColor = SuccessColor;
            }
            else if (preview.State == ActPreviewState.Paused)
            {
                status = "⏸ 已暂停 · 时间 " + preview.Time.ToString("0.00", CultureInfo.InvariantCulture) +
                         " s · 可拖动播放头擦洗或继续播放" + (AssetHasPlayModeOnlyNodes(preview.Asset) ? " · 含「需 Play 模式预览」节点：EditMode 下只校验不执行" : "");
                statusColor = WarningColor;
            }
            else
            {
                status = "就绪 · 独立预览场景「Act Preview」· 克隆 " + (preview.Clone != null ? preview.Clone.name : "") +
                         "（不可保存/不进 Build；工作场景对象不被写入）" +
                         (AssetHasPlayModeOnlyNodes(preview.Asset) ? " · 含「需 Play 模式预览」节点：EditMode 下只校验不执行，请用「Play 模式预览」真实验证" : "");
                statusColor = SuccessColor;
            }

            _previewStatusLabel.text = status;
            _previewStatusLabel.style.color = statusColor;
            _previewStatusLabel.tooltip = status;

            if (_previewSceneLabel != null)
            {
                if (playDomain && preview.PlayHost != null)
                {
                    _previewSceneLabel.text = "Play 临时场景：" + preview.PlayHost.SceneName;
                }
                else if (preview.PreviewScene.IsValid())
                {
                    _previewSceneLabel.text = "隔离场景：" + (string.IsNullOrEmpty(preview.PreviewScene.name) ? "Act Preview" : preview.PreviewScene.name);
                }
                else
                {
                    _previewSceneLabel.text = "隔离场景：未建立";
                }
            }

            if (_previewView != null)
            {
                if (playDomain && !preview.PlayPreviewRequested)
                {
                    _previewView.SetHint("已进入普通 Play 模式：预览已挂起。\n退出 Play 后自动恢复 EditMode 隔离预览。");
                    _previewView.SetCaption(null);
                }
                else if (playDomain && preview.PlayHostFailed)
                {
                    _previewView.SetHint("✗ Play 模式预览启动失败：\n" + (preview.PlayError ?? "未知原因"));
                    _previewView.SetCaption(null);
                }
                else if (playDomain && preview.IsWaitingForPlayDomainStart)
                {
                    _previewView.SetHint("正在进入 Play 模式隔离预览…");
                    _previewView.SetCaption(null);
                }
                else if (!playDomain && (preview.Clone == null || preview.Source == null))
                {
                    _previewView.SetHint(preview.Guidance ?? "未选择预览目标：在工具条「预览目标」选择当前工作场景的 GameObject 或 Prefab 资产。预览只克隆到隔离的 Act 预览场景。");
                    _previewView.SetCaption(null);
                }
                else if (!playDomain && preview.State == ActPreviewState.Error)
                {
                    _previewView.SetHint(preview.Guidance ?? preview.GateReason ?? "预览已禁用。");
                    _previewView.SetCaption(null);
                }
                else
                {
                    _previewView.SetHint(null);
                    if (playDomain && preview.PlayHost != null)
                    {
                        _previewView.SetCaption("Play 模式隔离预览 · 临时运行时场景 " + preview.PlayHost.SceneName +
                                                (preview.PlayHost.Clone != null ? " · 克隆 " + preview.PlayHost.Clone.name : "") +
                                                " · 不写入工作场景");
                    }
                    else if (preview.Clone != null)
                    {
                        _previewView.SetCaption("隔离预览场景 " + (preview.PreviewScene.IsValid() && !string.IsNullOrEmpty(preview.PreviewScene.name) ? preview.PreviewScene.name : "Act Preview") +
                                                " · 克隆 " + preview.Clone.name + " · 只写克隆");
                    }
                }
            }
        }
    }
}
