using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace PowerCellStudio.Editor.Act
{
    /// <summary>
    /// 窗口内的「Act 预览视图」：一个显示隔离预览场景渲染结果的 Image（RenderTexture），带未选目标引导与克隆/场景说明。
    /// 仅做显示；渲染由 <see cref="ActPreviewController.RenderIfNeeded"/> 驱动。
    /// Embedded preview render view (UI Toolkit Image showing the preview-scene RenderTexture) with guidance/caption overlays.
    /// </summary>
    public sealed class ActPreviewView : VisualElement
    {
        public const string ViewName = "ActPreviewView";
        public const string ImageName = "ActPreviewImage";
        public const string HintName = "ActPreviewViewHint";
        public const string CaptionName = "ActPreviewViewCaption";

        private readonly Image _image;
        private readonly Label _hint;
        private readonly Label _caption;

        /// <summary>视图布局尺寸变化（用于重建 RenderTexture 尺寸）。Raised when the laid-out size changes.</summary>
        public event Action<int, int> Resized;

        public ActPreviewView()
        {
            name = ViewName;
            style.position = Position.Relative;
            style.flexGrow = 1f;
            style.minHeight = 120f;
            style.backgroundColor = new Color(0.055f, 0.06f, 0.075f, 1f);
            style.borderTopLeftRadius = 3f;
            style.borderTopRightRadius = 3f;
            style.borderBottomLeftRadius = 3f;
            style.borderBottomRightRadius = 3f;
            style.overflow = Overflow.Hidden;
            style.borderTopWidth = 1f;
            style.borderBottomWidth = 1f;
            style.borderLeftWidth = 1f;
            style.borderRightWidth = 1f;
            style.borderTopColor = new Color(0.3f, 0.33f, 0.38f, 0.8f);
            style.borderBottomColor = new Color(0.3f, 0.33f, 0.38f, 0.8f);
            style.borderLeftColor = new Color(0.3f, 0.33f, 0.38f, 0.8f);
            style.borderRightColor = new Color(0.3f, 0.33f, 0.38f, 0.8f);

            _image = new Image
            {
                name = ImageName,
                scaleMode = ScaleMode.ScaleToFit,
                pickingMode = PickingMode.Ignore
            };
            _image.style.position = Position.Absolute;
            _image.style.left = 0f;
            _image.style.top = 0f;
            _image.style.right = 0f;
            _image.style.bottom = 0f;
            Add(_image);

            _hint = new Label();
            _hint.name = HintName;
            _hint.pickingMode = PickingMode.Ignore;
            _hint.style.position = Position.Absolute;
            _hint.style.left = 10f;
            _hint.style.right = 10f;
            _hint.style.top = 10f;
            _hint.style.bottom = 10f;
            _hint.style.whiteSpace = WhiteSpace.Normal;
            _hint.style.fontSize = 10.5f;
            _hint.style.color = new Color(0.72f, 0.77f, 0.84f, 1f);
            _hint.style.unityTextAlign = TextAnchor.MiddleCenter;
            _hint.style.backgroundColor = new Color(0.06f, 0.07f, 0.09f, 0.82f);
            _hint.style.paddingLeft = 10f;
            _hint.style.paddingRight = 10f;
            _hint.style.paddingTop = 8f;
            _hint.style.paddingBottom = 8f;
            _hint.style.display = DisplayStyle.Flex;
            Add(_hint);

            _caption = new Label();
            _caption.name = CaptionName;
            _caption.pickingMode = PickingMode.Ignore;
            _caption.style.position = Position.Absolute;
            _caption.style.left = 6f;
            _caption.style.right = 6f;
            _caption.style.bottom = 4f;
            _caption.style.fontSize = 9f;
            _caption.style.color = new Color(0.8f, 0.86f, 0.95f, 0.95f);
            _caption.style.backgroundColor = new Color(0.04f, 0.05f, 0.07f, 0.7f);
            _caption.style.whiteSpace = WhiteSpace.Normal;
            _caption.style.paddingLeft = 5f;
            _caption.style.paddingRight = 5f;
            _caption.style.paddingTop = 2f;
            _caption.style.paddingBottom = 2f;
            _caption.style.display = DisplayStyle.None;
            Add(_caption);

            RegisterCallback<GeometryChangedEvent>(OnGeometryChanged);
        }

        private void OnGeometryChanged(GeometryChangedEvent evt)
        {
            var width = Mathf.RoundToInt(contentRect.width);
            var height = Mathf.RoundToInt(contentRect.height);
            if (width < 16 || height < 16)
            {
                return;
            }

            var handler = Resized;
            if (handler != null)
            {
                handler(width, height);
            }
        }

        /// <summary>当前显示的纹理。Current displayed texture.</summary>
        public Texture Texture => _image.image;

        /// <summary>绑定渲染纹理（null 清除）。Binds the preview render texture.</summary>
        public void SetTexture(Texture texture)
        {
            if (!ReferenceEquals(_image.image, texture))
            {
                _image.image = texture;
            }
        }

        /// <summary>显示/隐藏未选目标（或阻塞）引导文案。</summary>
        public void SetHint(string text)
        {
            var show = !string.IsNullOrEmpty(text);
            _hint.text = text ?? string.Empty;
            _hint.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>显示/隐藏克隆与隔离预览场景的说明（captions）。</summary>
        public void SetCaption(string text)
        {
            var show = !string.IsNullOrEmpty(text);
            _caption.text = text ?? string.Empty;
            _caption.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>用于测试/取证读取引导文案。</summary>
        public string HintText => _hint.text;

        /// <summary>用于测试/取证读取说明文案。</summary>
        public string CaptionText => _caption.text;

        /// <summary>用于测试/取证读取 Image 是否可见（有纹理）。</summary>
        public bool HasTexture => _image.image != null;
    }
}
