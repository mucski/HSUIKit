using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HSUIKit
{
    // Vertical scroll view: RectMask2D viewport (never stencil Mask - broken by this game's
    // pipeline, see HSDebugUI), slim themed scrollbar, and eased mouse-wheel scrolling instead
    // of ScrollRect's instant jumps. Content is a VerticalLayoutGroup + ContentSizeFitter stack.
    public class KitScroll : KitElement, IScrollHandler, IBeginDragHandler
    {
        public const float WheelStep = 70f;
        public const float Gutter = 14f;
        /// <summary>Width of the drawn scrollbar track (the grabbable area is the whole Gutter).</summary>
        public const float BarWidth = 8f;
        /// <summary>The scrollbar thumb never gets shorter than this, however long the list.</summary>
        public const float MinThumb = 40f;

        public RectTransform Content;
        public ScrollRect ScrollRect;

        private RectTransform _viewport;
        private Image _handle;
        private KitScrollThumb _thumb;
        private float _target;
        private bool _animating;
        private GameObject _bar;
        private float _snappedHeight = -1f;

        // scroll range and position, straight from the layout (the thumb uses these: the stock Scrollbar's size/value
        // stay at their defaults, 0.2 and the bottom, until the ScrollRect next updates them - a short thumb at the bottom)
        internal float ContentHeight { get { return Content.rect.height; } }
        internal float ScrollMax { get { return Mathf.Max(0f, Content.rect.height - _viewport.rect.height); } }
        internal float ScrollY { get { return Content.anchoredPosition.y; } }

        public static KitScroll Create(Transform parent, int padH = 18, int padV = 14, float spacing = 10f, bool scrollbar = true, bool layoutContent = true)
        {
            RectTransform rt = Kit.Rect(parent, "Scroll");
            Kit.Fill(rt);
            KitScroll k = rt.gameObject.AddComponent<KitScroll>();

            // With a scrollbar the viewport stops before a fixed gutter (bar 6 px + 4 px edge + 4 px gap), so the
            // bar never sits on top of the content. The gutter stays when the bar hides, so nothing reflows.
            k._viewport = Kit.Rect(rt, "Viewport");
            Kit.Fill(k._viewport, 0f, 0f, scrollbar ? Gutter : 0f, 0f);
            Kit.HitArea(k._viewport.gameObject);
            Kit.AddClip(k._viewport.gameObject);

            RectTransform content = Kit.Rect(k._viewport, "Content");
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.sizeDelta = Vector2.zero;
            content.anchoredPosition = Vector2.zero;
            if (layoutContent)
            {
                VerticalLayoutGroup v = content.gameObject.AddComponent<VerticalLayoutGroup>();
                // The gutter already spaces the right side: keep the visible margins roughly even.
                v.padding = new RectOffset(padH, scrollbar ? Mathf.Max(0, padH - (int)Gutter + 4) : padH, padV, padV);
                v.spacing = spacing;
                v.childForceExpandWidth = true;
                v.childForceExpandHeight = false; // must be false with a ContentSizeFitter (HSDebugUI bug #1)
                ContentSizeFitter fit = content.gameObject.AddComponent<ContentSizeFitter>();
                fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            }
            k.Content = content;

            ScrollRect sr = rt.gameObject.AddComponent<ScrollRect>();
            sr.content = content;
            sr.viewport = k._viewport;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 0f; // wheel handled by OnScroll below
            sr.inertia = true;
            k.ScrollRect = sr;

            if (scrollbar)
            {
                // The bar's hit area is the whole gutter (easy to grab); the track drawn inside it is BarWidth wide.
                RectTransform barRt = Kit.Rect(rt, "Scrollbar");
                k._bar = barRt.gameObject;
                barRt.anchorMin = new Vector2(1f, 0f);
                barRt.anchorMax = new Vector2(1f, 1f);
                barRt.pivot = new Vector2(1f, 0.5f);
                barRt.sizeDelta = new Vector2(Gutter, -16f);
                barRt.anchoredPosition = Vector2.zero;
                Kit.HitArea(barRt.gameObject);
                RectTransform area = Kit.Rect(barRt, "Sliding Area");
                area.anchorMin = new Vector2(1f, 0f);
                area.anchorMax = new Vector2(1f, 1f);
                area.pivot = new Vector2(1f, 0.5f);
                area.sizeDelta = new Vector2(BarWidth, 0f);
                area.anchoredPosition = new Vector2(-3f, 0f);
                k._handle = Kit.Image(area, "Handle", null, Color.clear, false);
                // The stock Scrollbar keeps size/value in step with the ScrollRect but gets no handle: Unity sizes a
                // handle by visible/total, a sliver on a list of thousands of rows. KitScrollThumb draws a thumb of
                // at least MinThumb and does the dragging.
                Scrollbar sb = barRt.gameObject.AddComponent<Scrollbar>();
                sb.direction = Scrollbar.Direction.BottomToTop;
                sb.transition = Selectable.Transition.None;
                sb.interactable = false;
                Navigation nav = sb.navigation;
                nav.mode = Navigation.Mode.None;
                sb.navigation = nav;
                // NOT given to the ScrollRect (sr.verticalScrollbar): its default visibility, Permanent, re-activates the bar
                // in every layout pass, so the bar showed on pages that fit while LateUpdate hid it again each frame (a
                // canvas rebuild per frame, and a thumb with nothing to scroll). The thumb reads the layout itself.
                k._thumb = barRt.gameObject.AddComponent<KitScrollThumb>();
                k._thumb.Init(k, sb, area, k._handle);
                // Hidden until LateUpdate finds something to scroll: a frame drawn before that check (a busy
                // start-up screen) showed a bar on a page that fits.
                barRt.gameObject.SetActive(false);
            }

            k.Finish();
            return k;
        }

        protected override void ApplyTheme()
        {
            if (_handle != null)
            {
                Kit.SetSprite(_handle, Sprites.Pill(BarWidth));
                if (_thumb != null) _thumb.Restyle();
            }
        }

        public void OnScroll(PointerEventData e)
        {
            float max = Mathf.Max(0f, Content.rect.height - _viewport.rect.height);
            if (!_animating) _target = Content.anchoredPosition.y;
            _target = PixelTarget(Mathf.Clamp(_target - e.scrollDelta.y * WheelStep, 0f, max));
            _animating = true;
            ScrollRect.StopMovement();
        }

        public void OnBeginDrag(PointerEventData e)
        {
            _animating = false;
        }

        // The scrollbar is being dragged: stop the wheel glide so the two don't fight.
        internal void StopGlide()
        {
            _animating = false;
            ScrollRect.StopMovement();
        }

        public float ViewportHeight { get { return _viewport.rect.height; } }

        public void ScrollToTop()
        {
            _animating = false;
            Content.anchoredPosition = Vector2.zero;
        }

        // Glides just far enough that `child` (anything inside Content) is fully visible, with a small margin.
        public void ScrollIntoView(RectTransform child)
        {
            if (child == null) return;
            Vector3[] c = new Vector3[4];
            child.GetWorldCorners(c);
            float top = Content.rect.yMax - Content.InverseTransformPoint(c[1]).y;
            float bottom = Content.rect.yMax - Content.InverseTransformPoint(c[0]).y;
            float view = _viewport.rect.height;
            float current = _animating ? _target : Content.anchoredPosition.y;
            float max = Mathf.Max(0f, Content.rect.height - view);
            float t = current;
            if (top - 8f < current) t = top - 8f;
            else if (bottom + 8f > current + view) t = bottom + 8f - view;
            _target = PixelTarget(Mathf.Clamp(t, 0f, max));
            _animating = true;
            ScrollRect.StopMovement();
        }

        private void LateUpdate()
        {
            // page got taller/shorter: rows below the change moved, and a moved control keeps its old mesh
            float pageHeight = Content.rect.height;
            if (pageHeight != _snappedHeight)
            {
                _snappedHeight = pageHeight;
                KitPixelSnap.Resnap(Content);
            }
            // a scrollbar only when there is something to scroll: a full-height handle on a short page looked broken
            if (_bar != null)
            {
                bool need = Content.rect.height > _viewport.rect.height + 1f;
                if (_bar.activeSelf != need)
                    _bar.SetActive(need);
            }
            if (!_animating)
            {
                // content got shorter (filtered, rows removed) while scrolled down: ScrollRect's Clamped mode
                // only clamps during a drag / wheel, so glide back to the new end instead of showing blank space
                float max = Mathf.Max(0f, Content.rect.height - _viewport.rect.height);
                if (Content.anchoredPosition.y > max + 0.5f && !Input.GetMouseButton(0))
                {
                    _target = PixelTarget(max);
                    _animating = true;
                    ScrollRect.StopMovement();
                }
                SnapContent();
                return;
            }
            Vector2 p = Content.anchoredPosition;
            float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 16f);
            p.y = Mathf.Lerp(p.y, _target, k);
            if (Mathf.Abs(p.y - _target) < 0.5f)
            {
                p.y = _target;
                _animating = false;
            }
            Content.anchoredPosition = p;
        }

        // Glide targets are whole pixels, so a finished glide lands on the grid by itself. Rounding the
        // position every frame instead stalled the glide ~4 px short (at ~500 fps each step is < 0.5 px,
        // which rounded back) and rewrote it every frame - a canvas rebuild per frame and a creeping page.
        private float PixelTarget(float y)
        {
            float s = Content.lossyScale.y;
            if (s <= 0.0001f) return y;
            float maxPx = Mathf.Floor(Mathf.Max(0f, Content.rect.height - _viewport.rect.height) * s);
            return Mathf.Clamp(Mathf.Round(y * s), 0f, maxPx) / s;
        }

        // Whole-pixel scroll offsets only: a fractional offset moves every (pixel-snapped) label in the
        // page half a pixel off the grid and blurs it. Skipped while dragged / still gliding by inertia.
        private void SnapContent()
        {
            if (Input.GetMouseButton(0) || ScrollRect.velocity.sqrMagnitude > 1f) return;
            float s = Content.lossyScale.y;
            if (s <= 0.0001f) return;
            Vector2 p = Content.anchoredPosition;
            // Stay inside the scroll range: rounding past the end (fractional max) made ScrollRect clamp it
            // back every frame and the page twitched. Floor the end instead.
            float maxPx = Mathf.Floor(Mathf.Max(0f, Content.rect.height - _viewport.rect.height) * s);
            float y = Mathf.Clamp(Mathf.Round(p.y * s), 0f, maxPx) / s;
            if (Mathf.Abs(y - p.y) > 0.001f) Content.anchoredPosition = new Vector2(p.x, y);
        }
    }

    // Draws and drags a KitScroll's thumb: length = visible share of the track but never under MinThumb, and the
    // thumb travels the track minus its own length, so a long thumb still reaches both ends exactly.
    // Pressing the track outside the thumb jumps the thumb's centre there and keeps dragging.
    public class KitScrollThumb : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IInitializePotentialDragHandler,
        IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerEnterHandler, IPointerExitHandler
    {
        private KitScroll _owner;
        private Scrollbar _bar;
        private RectTransform _track;
        private Image _image;
        private float _grab;
        private bool _hover, _dragging;
        private float _lastLength = -1f, _lastPos = -1f;

        internal void Init(KitScroll owner, Scrollbar bar, RectTransform track, Image image)
        {
            _owner = owner;
            _bar = bar;
            _track = track;
            _image = image;
            RectTransform t = image.rectTransform;
            t.anchorMin = new Vector2(0f, 0f);
            t.anchorMax = new Vector2(1f, 0f);
            t.pivot = new Vector2(0.5f, 0f);
            t.anchoredPosition = Vector2.zero;
            t.sizeDelta = new Vector2(0f, KitScroll.MinThumb);
        }

        internal void Restyle()
        {
            if (_image == null) return;
            Color c = Kit.Alpha(Theme.TextDim, (_hover || _dragging) ? 0.6f : 0.35f);
            if (_image.color != c) _image.color = c;
        }

        // visible share of the page and position (1 = top), from the layout itself, not the stock Scrollbar's size/value
        private float Share()
        {
            float h = _owner.ContentHeight;
            return h <= 0.5f ? 1f : Mathf.Clamp01((h - _owner.ScrollMax) / h);
        }

        private float Value()
        {
            float max = _owner.ScrollMax;
            return max <= 0.5f ? 1f : 1f - Mathf.Clamp01(_owner.ScrollY / max);
        }

        private float Length(float track)
        {
            return Mathf.Min(track, Mathf.Max(Share() * track, KitScroll.MinThumb));
        }

        private void LateUpdate()
        {
            if (_bar == null || _image == null || _owner == null) return;
            float track = _track.rect.height;
            float length = Mathf.Round(Length(track));
            float pos = Mathf.Round(Value() * (track - length));
            if (length == _lastLength && pos == _lastPos) return;
            _lastLength = length;
            _lastPos = pos;
            RectTransform t = _image.rectTransform;
            t.sizeDelta = new Vector2(0f, length);
            t.anchoredPosition = new Vector2(0f, pos);
        }

        // pointer height above the track's bottom edge, in track units
        private bool Local(PointerEventData e, out float y)
        {
            Vector2 p;
            y = 0f;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_track, e.position, e.pressEventCamera, out p)) return false;
            y = p.y - _track.rect.yMin;
            return true;
        }

        private void MoveTo(float y)
        {
            float track = _track.rect.height;
            float travel = track - Length(track);
            if (travel <= 0.5f) return;
            _owner.StopGlide();
            _owner.ScrollRect.verticalNormalizedPosition = Mathf.Clamp01((y - _grab) / travel);
        }

        public void OnPointerDown(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || _owner == null) return;
            float y;
            if (!Local(e, out y)) return;
            float track = _track.rect.height;
            float length = Length(track);
            float bottom = Value() * (track - length);
            if (y >= bottom && y <= bottom + length) _grab = y - bottom;
            else
            {
                _grab = length * 0.5f;
                MoveTo(y);
            }
            _dragging = true;
            Restyle();
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left) return;
            _dragging = false;
            Restyle();
        }

        public void OnInitializePotentialDrag(PointerEventData e)
        {
            e.useDragThreshold = false;
        }

        public void OnBeginDrag(PointerEventData e) { }

        public void OnDrag(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left || _owner == null) return;
            float y;
            if (Local(e, out y)) MoveTo(y);
        }

        public void OnEndDrag(PointerEventData e) { }

        public void OnPointerEnter(PointerEventData e) { _hover = true; Restyle(); }
        public void OnPointerExit(PointerEventData e) { _hover = false; Restyle(); }

        private void OnDisable()
        {
            _hover = false;
            _dragging = false;
            Restyle();
        }
    }
}
