using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace HSUIKit
{
    // Row control: label, hex readout, color chip. Click opens the KitColorPicker popup.
    public class KitColorField : KitElement, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerClickHandler
    {
        private const float ChipW = 64f, ChipH = 26f;

        public ColorHandler OnChanged;   // live, while dragging in the picker
        public ColorHandler OnCommitted; // once, when the picker closes
        public bool ShowAlpha;

        private Color _value;
        private Text _label, _hex;
        private RectTransform _chip;
        private Image _checker, _color, _outline;

        public Color Value
        {
            get { return _value; }
            set { SetValue(value, false); }
        }

        public static KitColorField Create(Transform parent, string label, Color value, bool showAlpha, ColorHandler onChanged)
        {
            RectTransform rt = KitLayout.Row(parent, 10f);
            rt.name = "ColorField " + label;
            Kit.HitArea(rt.gameObject);
            Kit.Layout(rt.gameObject, -1f, 32f);
            KitColorField f = rt.gameObject.AddComponent<KitColorField>();
            f.OnChanged = onChanged;
            f.ShowAlpha = showAlpha;

            f._label = Kit.MakeText(rt, "Label", label, Theme.FontSize, Theme.Text, TextAnchor.MiddleLeft);
            f._label.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            f._hex = Kit.MakeText(rt, "Hex", "", Theme.SmallSize, Theme.TextDim, TextAnchor.MiddleRight);

            f._chip = Kit.Rect(rt, "Chip");
            Kit.Layout(f._chip.gameObject, ChipW, ChipH);
            f._checker = Kit.Image(f._chip, "Checker", Sprites.Checker((int)ChipW, (int)ChipH, 6), Color.white);
            Kit.Fill(f._checker.rectTransform);
            f._color = Kit.Image(f._chip, "Color", null, Color.white);
            Kit.Fill(f._color.rectTransform);
            f._outline = Kit.Image(f._chip, "Outline", null, Color.clear);
            Kit.Fill(f._outline.rectTransform);

            f.Finish();
            f.SetValue(value, false);
            return f;
        }

        protected override void ApplyTheme()
        {
            _label.font = Kit.Font; _label.fontSize = Theme.FontSize; _label.color = Theme.Text;
            _hex.font = Kit.Font; _hex.fontSize = Theme.SmallSize; _hex.color = Theme.TextDim;
            Kit.SetSprite(_color, Sprites.Rounded(6));
            Kit.SetSprite(_outline, Sprites.Outline(6, 1));
            _outline.color = Kit.Alpha(Color.white, 0.18f);
        }

        public void SetValue(Color c, bool notify)
        {
            _value = c;
            if (!ShowAlpha) _value.a = 1f;
            _color.color = _value;
            _hex.text = ShowAlpha ? Theme.ToHex(_value) : Theme.ToHex(_value).Substring(0, 7);
            if (notify && OnChanged != null)
            {
                try { OnChanged(_value); }
                catch (System.Exception ex) { Log.Write("KitColorField.OnChanged threw: " + ex); }
            }
        }

        public void OnPointerEnter(PointerEventData e) { Tween.Scale(_chip, 1.06f, 0.2f, Ease.OutCubic); }

        public void OnPointerExit(PointerEventData e) { Tween.Scale(_chip, 1f, 0.2f, Ease.OutCubic); }

        public void OnPointerDown(PointerEventData e) { }

        public void OnPointerClick(PointerEventData e)
        {
            if (e.button != PointerEventData.InputButton.Left) return;
            KitColorPicker.Open(_chip, _value, ShowAlpha,
                delegate(Color c) { SetValue(c, true); },
                delegate(Color c)
                {
                    if (OnCommitted == null) return;
                    try { OnCommitted(c); }
                    catch (System.Exception ex) { Log.Write("KitColorField.OnCommitted threw: " + ex); }
                });
        }
    }

    // Colour picker popup: saturation/value square, hue bar, optional alpha bar, old/new preview and
    // hex entry on top; below, a  RGB | HSV | HSL | Saved  switch. The first three show typed channel
    // rows (Studio's units: RGB 0-255, H 0-360, S/V/L/A 0-100); Saved holds 30 colour slots kept in
    // Plugins/HSUIKit/colors.txt plus the preset and recently-used rows. Every edit reports live via onChanged.
    public class KitColorPicker : MonoBehaviour
    {
        private const int W = 300, Pad = 12, Inner = W - 2 * Pad, SvH = 150, BarH = 12, R = 6;
        private const int RowH = 24, RowGap = 6, TagW = 18, NumW = 52, TrackW = Inner - TagW - 6 - NumW - 8;
        private const int PageH = 160, SlotSize = 22, SlotCols = 10;
        private const int ModeRgb = 0, ModeHsv = 1, ModeHsl = 2, ModeSaved = 3;

        private static readonly List<Color> Recent = new List<Color>();
        private static readonly string[] Presets =
            { "#FFFFFF", "#9AA0AE", "#1B1D22", "#F0616D", "#FF9A3D", "#F5C84E", "#3DD68C", "#5B8CFF" };
        private static readonly string[] ModeNames = { "RGB", "HSV", "HSL", "Saved" };
        private static readonly string[][] Tags =
        {
            new string[] { "R", "G", "B", "A" },
            new string[] { "H", "S", "V", "A" },
            new string[] { "H", "S", "L", "A" },
        };

        private float _h, _s, _v, _a;
        private float _sl, _l;          // HSL view of the colour, kept so S survives L at 0 or 1
        private Color _initial;
        private bool _alpha;
        private ColorHandler _onChanged, _onClosed;
        private VoidHandler _closeHandler;
        private RectTransform _blocker;
        private bool _closing;
        private int _mode;

        private Image _svBase, _alphaFade, _newChip;
        private RectTransform _svHandle, _hueHandle, _alphaHandle;
        private KitInput _hex;
        private RectTransform[] _pages;
        private ChannelRow[][] _rows;
        private KitColorSlot[] _slots;

        // One typed channel: scrubbable tag, gradient track with a handle, number box.
        private sealed class ChannelRow
        {
            public int Mode, Index;
            public Image Base, Ramp1, Ramp2;
            public RectTransform Handle;
            public KitNumberInput Number;
        }

        public Color Current
        {
            get
            {
                Color c = Sprites.HsvToRgb(_h, _s, _v);
                c.a = _alpha ? _a : 1f;
                return c;
            }
        }

        public static KitColorPicker Open(RectTransform anchor, Color initial, bool alpha, ColorHandler onChanged, ColorHandler onClosed)
        {
            Kit.Ensure();
            KitTooltip.HideNow();

            RectTransform rt = Kit.Rect(Kit.PopupLayer, "ColorPicker");
            KitColorPicker p = rt.gameObject.AddComponent<KitColorPicker>();
            p._initial = initial;
            p._alpha = alpha;
            p._onChanged = onChanged;
            p._onClosed = onClosed;
            p._closeHandler = p.Close;
            Sprites.RgbToHsv(initial, out p._h, out p._s, out p._v);
            p._a = initial.a;
            p.SyncHsl();
            p._mode = Mathf.Clamp(KitColorStore.Mode, 0, ModeNames.Length - 1);

            KitPopup.Open(p._closeHandler);
            // Blocker must sit UNDER the picker: create it, then move it just before us.
            p._blocker = KitPopup.CreateBlocker(p.Close);
            p._blocker.SetSiblingIndex(rt.GetSiblingIndex());

            float y = Pad;
            p.BuildSv(rt, y);
            y += SvH + 10;
            p.BuildHue(rt, y);
            y += BarH + 10;
            if (alpha)
            {
                p.BuildAlpha(rt, y);
                y += BarH + 10;
            }
            y += 2;
            p.BuildPreviewRow(rt, y);
            y += 30 + 12;
            p.BuildModeSwitch(rt, y);
            y += 30 + 10;
            p.BuildPages(rt, y);
            y += PageH + Pad;

            // Background layers go first (behind everything built above).
            int blur = Mathf.Max(1, Theme.ShadowSize / 2);
            Image outline = Kit.Image(rt, "Outline", Sprites.Outline(Theme.Radius, 1), Theme.Border);
            Kit.Fill(outline.rectTransform);
            Image bg = Kit.Image(rt, "Bg", Sprites.Rounded(Theme.Radius), Kit.Alpha(Theme.Surface, 1f), true);
            Kit.Fill(bg.rectTransform);
            bg.transform.SetAsFirstSibling();
            Image shadow = Kit.Image(rt, "Shadow", Sprites.Shadow(Theme.Radius, blur), new Color(0f, 0f, 0f, Theme.ShadowAlpha));
            Kit.Fill(shadow.rectTransform, -blur, -blur - 4f, -blur, -blur + 4f);
            shadow.transform.SetAsFirstSibling();

            bool up = KitPopup.PlaceNear(rt, anchor, new Vector2(W, y), 8f);
            // Anchor to the chip's right edge rather than its left when that fits better.
            Vector3[] c = new Vector3[4];
            anchor.GetWorldCorners(c);
            float right = Kit.WorldToLocal(Kit.PopupLayer, c[3]).x;
            Vector2 pos = rt.anchoredPosition;
            pos.x = Mathf.Clamp(right - W, Kit.PopupLayer.rect.xMin + 6f, Kit.PopupLayer.rect.xMax - W - 6f);
            rt.anchoredPosition = pos;

            p.Refresh(true);

            CanvasGroup g = rt.gameObject.AddComponent<CanvasGroup>();
            g.alpha = 0f;
            rt.pivot = new Vector2(1f, up ? 0f : 1f);
            rt.anchoredPosition = pos + new Vector2(W, 0f);
            Tween.Fade(g, 1f, 0.16f, Ease.OutQuad);
            Tween.SlideIn(rt, new Vector2(0f, up ? -8f : 8f), 0.2f, Ease.OutCubic);
            return p;
        }

        private static Color[] PresetColors()
        {
            Color[] c = new Color[Presets.Length];
            for (int i = 0; i < c.Length; i++) c[i] = Theme.Hex(Presets[i]);
            return c;
        }

        private static RectTransform Place(Transform parent, string name, float x, float y, float w, float h)
        {
            RectTransform rt = Kit.Rect(parent, name);
            Kit.Anchor(rt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(x, -y), new Vector2(w, h));
            return rt;
        }

        private void BuildSv(RectTransform root, float y)
        {
            RectTransform sv = Place(root, "SV", Pad, y, Inner, SvH);
            _svBase = Kit.Image(sv, "Hue", Sprites.Rounded(R), Color.red);
            Kit.Fill(_svBase.rectTransform);
            Image white = Kit.Image(sv, "White", Sprites.FadeRight(Inner, SvH, R, true), Color.white);
            Kit.Fill(white.rectTransform);
            Image black = Kit.Image(sv, "Black", Sprites.FadeUp(Inner, SvH, R), Color.black);
            Kit.Fill(black.rectTransform);
            Image ol = Kit.Image(sv, "Outline", Sprites.Outline(R, 1), Kit.Alpha(Color.white, 0.12f));
            Kit.Fill(ol.rectTransform);

            Kit.HitArea(sv.gameObject);
            KitDragArea d = sv.gameObject.AddComponent<KitDragArea>();
            d.OnPoint = delegate(float x, float yy) { _s = x; _v = yy; ChangedHsv(); };
            d.OnRelease = delegate { Tween.Scale(_svHandle, 1f, 0.2f, Ease.OutBack); };
            KitHoverClick.On(sv.gameObject).OnDown = delegate { Tween.Scale(_svHandle, 1.25f, 0.15f, Ease.OutQuad); };

            _svHandle = Handle(sv, 16f, 16f, Sprites.Ring);
        }

        private void BuildHue(RectTransform root, float y)
        {
            RectTransform bar = Place(root, "HueBar", Pad, y, Inner, BarH);
            Image img = Kit.Image(bar, "Hue", Sprites.HueBar(Inner, BarH, R), Color.white);
            Kit.Fill(img.rectTransform);
            Kit.HitArea(bar.gameObject);
            KitDragArea d = bar.gameObject.AddComponent<KitDragArea>();
            d.OnPoint = delegate(float x, float yy) { _h = Mathf.Min(x, 0.9999f); ChangedHsv(); };
            _hueHandle = Handle(bar, 8f, 20f, Sprites.Pill(8f));
        }

        private void BuildAlpha(RectTransform root, float y)
        {
            RectTransform bar = Place(root, "AlphaBar", Pad, y, Inner, BarH);
            Image checker = Kit.Image(bar, "Checker", Sprites.Checker(Inner, BarH, R), Color.white);
            Kit.Fill(checker.rectTransform);
            _alphaFade = Kit.Image(bar, "Fade", Sprites.FadeRight(Inner, BarH, R, false), Color.white);
            Kit.Fill(_alphaFade.rectTransform);
            Kit.HitArea(bar.gameObject);
            KitDragArea d = bar.gameObject.AddComponent<KitDragArea>();
            d.OnPoint = delegate(float x, float yy) { _a = x; Changed(); };
            _alphaHandle = Handle(bar, 8f, 20f, Sprites.Pill(8f));
        }

        // White handle with a soft dark halo so it reads on any color.
        private static RectTransform Handle(RectTransform parent, float w, float h, Sprite sprite)
        {
            RectTransform holder = Kit.Rect(parent, "Handle");
            Kit.Anchor(holder, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(w, h));
            Image shadow = Kit.Image(holder, "Shadow", Sprites.CircleShadow, new Color(0f, 0f, 0f, 0.45f));
            float s = Mathf.Max(w, h) * 64f / 40f;
            Kit.Anchor(shadow.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(s * (w / Mathf.Max(w, h)) + 8f, s * (h / Mathf.Max(w, h))));
            Image img = Kit.Image(holder, "Knob", sprite, Color.white);
            Kit.Fill(img.rectTransform);
            return holder;
        }

        private void BuildPreviewRow(RectTransform root, float y)
        {
            RectTransform oldChip = Place(root, "Old", Pad, y, 26f, 30f);
            Chip(oldChip, _initial);
            KitTooltip.Attach(oldChip.gameObject, "Original - click to revert");
            KitHoverClick h = KitHoverClick.On(oldChip.gameObject);
            h.OnClick = delegate { SetColor(_initial); };
            RectTransform newChip = Place(root, "New", Pad + 28f, y, 26f, 30f);
            _newChip = Chip(newChip, Current);

            RectTransform hexRt = Place(root, "HexHolder", Pad + 64f, y, Inner - 64f, 30f);
            _hex = KitInput.Create(hexRt, _alpha ? "#RRGGBBAA" : "#RRGGBB", "", null);
            Kit.Fill((RectTransform)_hex.transform);
            _hex.Field.characterLimit = 9;
            _hex.OnSubmit = delegate(string s)
            {
                Color c;
                if (TryParseHex(s, out c)) SetColor(c);
                Refresh(true);
            };
        }

        private static Image Chip(RectTransform rt, Color c)
        {
            Kit.HitArea(rt.gameObject);
            Image checker = Kit.Image(rt, "Checker", Sprites.Checker(26, 30, 5), Color.white);
            Kit.Fill(checker.rectTransform);
            Image color = Kit.Image(rt, "Color", Sprites.Rounded(5), c);
            Kit.Fill(color.rectTransform);
            Image ol = Kit.Image(rt, "Outline", Sprites.Outline(5, 1), Kit.Alpha(Color.white, 0.15f));
            Kit.Fill(ol.rectTransform);
            return color;
        }

        private void BuildModeSwitch(RectTransform root, float y)
        {
            RectTransform holder = Place(root, "Mode", Pad, y, Inner, 30f);
            KitSegmented seg = KitSegmented.Create(holder, ModeNames, _mode, delegate(int i) { SetMode(i); });
            Kit.Fill((RectTransform)seg.transform);
        }

        private void BuildPages(RectTransform root, float y)
        {
            _pages = new RectTransform[ModeNames.Length];
            _rows = new ChannelRow[3][];
            int count = _alpha ? 4 : 3;
            for (int m = 0; m < 3; m++)
            {
                _pages[m] = Place(root, "Page " + ModeNames[m], Pad, y, Inner, PageH);
                _rows[m] = new ChannelRow[count];
                for (int i = 0; i < count; i++) _rows[m][i] = BuildChannel(_pages[m], m, i, i * (RowH + RowGap));
            }
            _pages[ModeSaved] = Place(root, "Page Saved", Pad, y, Inner, PageH);
            BuildSaved(_pages[ModeSaved]);
            for (int m = 0; m < _pages.Length; m++) _pages[m].gameObject.SetActive(m == _mode);
        }

        private ChannelRow BuildChannel(RectTransform page, int mode, int index, float y)
        {
            ChannelRow row = new ChannelRow();
            row.Mode = mode;
            row.Index = index;
            RectTransform rt = Place(page, "Row " + Tags[mode][index], 0f, y, Inner, RowH);

            Text tag = Kit.MakeText(rt, "Tag", Tags[mode][index], Theme.FontSize, Theme.TextDim, TextAnchor.MiddleCenter);
            Kit.Anchor(tag.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(TagW, RowH));
            KitTooltip.Attach(tag.gameObject, "Drag sideways to adjust (Shift = faster, Ctrl = finer)");

            RectTransform track = Kit.Rect(rt, "Track");
            Kit.Anchor(track, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(TagW + 6f, 0f), new Vector2(TrackW, BarH));
            bool isHue = index == 0 && mode != ModeRgb;
            bool isAlpha = index == 3;
            if (isAlpha)
            {
                Image checker = Kit.Image(track, "Checker", Sprites.Checker(TrackW, BarH, R), Color.white);
                Kit.Fill(checker.rectTransform);
                row.Ramp1 = Kit.Image(track, "Fade", Sprites.FadeRight(TrackW, BarH, R, false), Color.white);
                Kit.Fill(row.Ramp1.rectTransform);
            }
            else if (isHue)
            {
                Image hue = Kit.Image(track, "Hue", Sprites.HueBar(TrackW, BarH, R), Color.white);
                Kit.Fill(hue.rectTransform);
            }
            else
            {
                row.Base = Kit.Image(track, "Base", Sprites.Rounded(R), Color.white);
                Kit.Fill(row.Base.rectTransform);
                bool threeStop = mode == ModeHsl && index == 2;
                row.Ramp1 = Kit.Image(track, "Low", Sprites.Ramp(TrackW, BarH, R, 0f, threeStop ? 0.5f : 1f, false), Color.black);
                Kit.Fill(row.Ramp1.rectTransform);
                if (threeStop)
                {
                    row.Ramp2 = Kit.Image(track, "High", Sprites.Ramp(TrackW, BarH, R, 0.5f, 1f, true), Color.white);
                    Kit.Fill(row.Ramp2.rectTransform);
                }
            }
            Kit.HitArea(track.gameObject);
            KitDragArea d = track.gameObject.AddComponent<KitDragArea>();
            d.OnPoint = delegate(float x, float yy) { SetChannel(row.Mode, row.Index, x); };
            row.Handle = Handle(track, 8f, 20f, Sprites.Pill(8f));

            RectTransform numRt = Kit.Rect(rt, "Number");
            Kit.Anchor(numRt, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(NumW, RowH));
            float scale = ChannelScale(mode, index);
            row.Number = KitNumberInput.Create(numRt, 0f, true, delegate(float v) { SetChannel(row.Mode, row.Index, v / scale); });
            Kit.Fill((RectTransform)row.Number.transform);
            row.Number.Min = 0f;
            // Hue, saturation and alpha have hard ends; RGB, V and L stay open so HDR colours survive typing.
            if (isHue) row.Number.Max = 360f;
            else if (isAlpha || (index == 1 && mode != ModeRgb)) row.Number.Max = 100f;
            row.Number.Step = scale > 200f ? 1f : 0.5f;
            row.Number.AttachScrub(tag.gameObject, tag);
            return row;
        }

        private static float ChannelScale(int mode, int index)
        {
            if (index == 3) return 100f;
            if (mode == ModeRgb) return 255f;
            return index == 0 ? 360f : 100f;
        }

        private void BuildSaved(RectTransform page)
        {
            RectTransform capRt = Place(page, "Caption", 0f, 0f, Inner, 16f);
            KitText cap = KitText.Create(capRt, "Right-click a slot to save the colour", TextRole.Small, false);
            Kit.Fill((RectTransform)cap.transform);
            cap.Text.alignment = TextAnchor.MiddleLeft;

            float gap = (Inner - SlotCols * SlotSize) / (float)(SlotCols - 1);
            _slots = new KitColorSlot[KitColorStore.SlotCount];
            for (int i = 0; i < _slots.Length; i++)
            {
                int col = i % SlotCols, rowIdx = i / SlotCols;
                RectTransform srt = Place(page, "Slot " + i, col * (SlotSize + gap), 22f + rowIdx * (SlotSize + 6f), SlotSize, SlotSize);
                int index = i;
                _slots[i] = KitColorSlot.Create(srt, delegate(int button) { OnSlot(index, button); });
                _slots[i].Show(KitColorStore.Filled[i], KitColorStore.Slots[i]);
            }
            float y = 22f + 3 * (SlotSize + 6f) + 4f;
            BuildSwatchRow(page, y, "Presets", PresetColors());
            y += SlotSize + 6f;
            if (Recent.Count > 0) BuildSwatchRow(page, y, "Recent", Recent.ToArray());
        }

        // Left = use (or store into an empty slot), right = store the current colour, middle = clear.
        private void OnSlot(int index, int button)
        {
            if (button == 0 && KitColorStore.Filled[index])
            {
                SetColor(KitColorStore.Slots[index]);
                return;
            }
            if (button == 2) KitColorStore.Clear(index);
            else KitColorStore.Store(index, Current);
            _slots[index].Show(KitColorStore.Filled[index], KitColorStore.Slots[index]);
            _slots[index].Pop();
        }

        private void BuildSwatchRow(RectTransform root, float y, string name, Color[] colors)
        {
            RectTransform row = Place(root, name, 0f, y, Inner, 22f);
            HorizontalLayoutGroup hl = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hl.spacing = (Inner - 8 * 22f) / 7f;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childForceExpandWidth = false;
            hl.childForceExpandHeight = false;
            for (int i = 0; i < colors.Length && i < 8; i++)
            {
                Color c = colors[i];
                KitSwatch.Create(row, c, 22f, delegate { SetColor(c); });
            }
        }

        private void SetMode(int mode)
        {
            if (mode == _mode) return;
            _mode = mode;
            for (int m = 0; m < _pages.Length; m++) _pages[m].gameObject.SetActive(m == mode);
            KitColorStore.SetMode(mode);
            Refresh(false);
        }

        // value is 0..1 in the channel's natural range (may exceed 1 for HDR RGB / V / L).
        private void SetChannel(int mode, int index, float value)
        {
            value = Mathf.Max(0f, value);
            if (index == 3) { _a = Mathf.Clamp01(value); Changed(); return; }
            if (mode == ModeRgb)
            {
                Color c = Current;
                if (index == 0) c.r = value; else if (index == 1) c.g = value; else c.b = value;
                SetRgbKeepHue(c);
                ChangedHsv();
                return;
            }
            if (index == 0)
            {
                _h = Mathf.Min(value, 0.9999f);
                ChangedHsv();
                return;
            }
            if (mode == ModeHsv)
            {
                if (index == 1) _s = Mathf.Clamp01(value); else _v = value;
                ChangedHsv();
                return;
            }
            // HSL edit: keep _sl/_l as typed and derive HSV from them.
            if (index == 1) _sl = Mathf.Clamp01(value); else _l = value;
            float v = _l + _sl * Mathf.Max(0f, Mathf.Min(_l, 1f - _l));
            if (v > 0f) _s = Mathf.Clamp01(2f * (1f - _l / v));
            _v = v;
            Changed();
        }

        // Greys have no hue; keep the old one so dragging through grey doesn't snap the hue to red.
        private void SetRgbKeepHue(Color c)
        {
            float h;
            Sprites.RgbToHsv(c, out h, out _s, out _v);
            if (_s > 0f) _h = h;
        }

        private void SetColor(Color c)
        {
            SetRgbKeepHue(c);
            _a = c.a;
            ChangedHsv();
        }

        private void SyncHsl()
        {
            float l = _v * (1f - _s * 0.5f);
            float m = Mathf.Min(l, 1f - l);
            if (m > 0.0001f) _sl = Mathf.Clamp01((_v - l) / m);
            _l = l;
        }

        private void ChangedHsv()
        {
            SyncHsl();
            Changed();
        }

        private void Changed()
        {
            Refresh(false);
            if (_onChanged != null)
            {
                try { _onChanged(Current); }
                catch (System.Exception ex) { Log.Write("KitColorPicker onChanged threw: " + ex); }
            }
        }

        private void Refresh(bool forceHex)
        {
            Color c = Current;
            _svBase.color = Sprites.HsvToRgb(_h, 1f, 1f);
            SetAnchor(_svHandle, _s, Mathf.Clamp01(_v));
            SetAnchor(_hueHandle, _h, 0.5f);
            if (_alphaHandle != null)
            {
                SetAnchor(_alphaHandle, _a, 0.5f);
                _alphaFade.color = Opaque(c);
            }
            _newChip.color = c;
            if (forceHex || !_hex.Field.isFocused)
            {
                string hex = Theme.ToHex(c);
                _hex.Text = _alpha ? hex : hex.Substring(0, 7);
            }
            if (_mode < ModeSaved)
            {
                ChannelRow[] rows = _rows[_mode];
                for (int i = 0; i < rows.Length; i++) RefreshRow(rows[i], c);
            }
        }

        private void RefreshRow(ChannelRow row, Color c)
        {
            float value;
            Color lo = Color.black, hi = Color.white, mid = Color.white;
            int m = row.Mode, i = row.Index;
            if (i == 3)
            {
                value = _a;
                row.Ramp1.color = Clamp(c);
            }
            else if (m == ModeRgb)
            {
                value = i == 0 ? c.r : i == 1 ? c.g : c.b;
                lo = c; hi = c;
                if (i == 0) { lo.r = 0f; hi.r = 1f; } else if (i == 1) { lo.g = 0f; hi.g = 1f; } else { lo.b = 0f; hi.b = 1f; }
            }
            else if (i == 0)
            {
                value = _h;
            }
            else if (m == ModeHsv)
            {
                value = i == 1 ? _s : _v;
                if (i == 1) { lo = Sprites.HsvToRgb(_h, 0f, _v); hi = Sprites.HsvToRgb(_h, 1f, _v); }
                else hi = Sprites.HsvToRgb(_h, _s, 1f);
            }
            else
            {
                value = i == 1 ? _sl : _l;
                if (i == 1) { lo = HslToRgb(_h, 0f, _l); hi = HslToRgb(_h, 1f, _l); }
                else mid = HslToRgb(_h, _sl, 0.5f);
            }

            if (row.Base != null)
            {
                row.Base.color = Clamp(row.Ramp2 != null ? mid : hi);
                row.Ramp1.color = Clamp(lo);
            }
            SetAnchor(row.Handle, Mathf.Clamp01(value), 0.5f);
            if (!row.Number.Input.Field.isFocused)
            {
                float shown = Mathf.Round(value * ChannelScale(m, i));
                if (!Mathf.Approximately(shown, row.Number.Value)) row.Number.SetValue(shown, false);
            }
        }

        private static Color HslToRgb(float h, float s, float l)
        {
            float v = l + s * Mathf.Max(0f, Mathf.Min(l, 1f - l));
            float sv = v > 0f ? 2f * (1f - l / v) : 0f;
            return Sprites.HsvToRgb(h, Mathf.Clamp01(sv), v);
        }

        private static Color Opaque(Color c) { return new Color(c.r, c.g, c.b, 1f); }

        private static Color Clamp(Color c) { return new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b), 1f); }

        private static void SetAnchor(RectTransform rt, float x, float y)
        {
            Vector2 a = new Vector2(x, y);
            rt.anchorMin = a;
            rt.anchorMax = a;
            rt.anchoredPosition = Vector2.zero;
        }

        private static bool TryParseHex(string s, out Color c)
        {
            c = Color.white;
            s = (s ?? "").Trim().TrimStart('#');
            if (s.Length != 6 && s.Length != 8) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (System.Uri.IsHexDigit(s[i])) continue;
                return false;
            }
            c = Theme.Hex("#" + s);
            return true;
        }

        public void Close()
        {
            if (_closing) return;
            _closing = true;
            KitPopup.Forget(_closeHandler);
            if (_blocker != null) Destroy(_blocker.gameObject);

            Color result = Current;
            if (Theme.ToHex(result) != Theme.ToHex(_initial))
            {
                for (int i = Recent.Count - 1; i >= 0; i--)
                {
                    if (Theme.ToHex(Recent[i]) == Theme.ToHex(result)) Recent.RemoveAt(i);
                }
                Recent.Insert(0, result);
                if (Recent.Count > 8) Recent.RemoveAt(Recent.Count - 1);
            }

            CanvasGroup g = GetComponent<CanvasGroup>();
            g.blocksRaycasts = false;
            GameObject go = gameObject;
            Tween.Fade(g, 0f, 0.12f, Ease.InQuad, delegate { if (go != null) Destroy(go); });

            if (_onClosed != null)
            {
                try { _onClosed(result); }
                catch (System.Exception ex) { Log.Write("KitColorPicker onClosed threw: " + ex); }
            }
        }
    }

    // One saved-colour slot in the picker: filled = checker + colour, empty = faint tile with a plus.
    internal sealed class KitColorSlot : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerClickHandler
    {
        private IntHandler _onClick;
        private Image _empty, _plus, _checker, _color;
        private KitTooltip _tip;

        public static KitColorSlot Create(RectTransform rt, IntHandler onClick)
        {
            KitColorSlot s = rt.gameObject.AddComponent<KitColorSlot>();
            s._onClick = onClick;
            Kit.HitArea(rt.gameObject);
            int size = Mathf.RoundToInt(rt.sizeDelta.x);
            s._empty = Kit.Image(rt, "Empty", Sprites.Rounded(5), Kit.Alpha(Theme.Text, 0.06f));
            Kit.Fill(s._empty.rectTransform);
            s._plus = Kit.Image(rt, "Plus", Sprites.Plus, Kit.Alpha(Theme.TextDim, 0.5f));
            Kit.Fill(s._plus.rectTransform, 6f, 6f, 6f, 6f);
            s._checker = Kit.Image(rt, "Checker", Sprites.Checker(size, size, 5), Color.white);
            Kit.Fill(s._checker.rectTransform);
            s._color = Kit.Image(rt, "Color", Sprites.Rounded(5), Color.white);
            Kit.Fill(s._color.rectTransform);
            Image outline = Kit.Image(rt, "Outline", Sprites.Outline(5, 1), Kit.Alpha(Color.white, 0.15f));
            Kit.Fill(outline.rectTransform);
            s._tip = KitTooltip.Attach(rt.gameObject, "");
            return s;
        }

        public void Show(bool filled, Color c)
        {
            _empty.enabled = !filled;
            _plus.enabled = !filled;
            _checker.enabled = filled;
            _color.enabled = filled;
            _color.color = c;
            _tip.Text = filled
                ? Theme.ToHex(c) + "\nClick: use. Right-click: save current here. Middle-click: clear."
                : "Empty\nClick or right-click: save the current colour here.";
        }

        public void Pop()
        {
            transform.localScale = new Vector3(0.8f, 0.8f, 1f);
            Tween.Scale(transform, 1f, 0.3f, Ease.OutBack);
        }

        public void OnPointerEnter(PointerEventData e) { Tween.Scale(transform, 1.1f, 0.15f, Ease.OutCubic); }

        public void OnPointerExit(PointerEventData e) { Tween.Scale(transform, 1f, 0.2f, Ease.OutCubic); }

        public void OnPointerDown(PointerEventData e) { } // claim the press so the click routes here

        public void OnPointerClick(PointerEventData e)
        {
            int button = e.button == PointerEventData.InputButton.Left ? 0 : e.button == PointerEventData.InputButton.Right ? 1 : 2;
            if (_onClick == null) return;
            try { _onClick(button); }
            catch (System.Exception ex) { Log.Write("KitColorSlot click threw: " + ex); }
        }
    }

    // Plugins/HSUIKit/colors.txt: the picker's saved colour slots and last mode. On first use it is
    // seeded from the colours saved in Studio's own colour window (UserData/Save/ColorPresets.dat).
    internal static class KitColorStore
    {
        public const int SlotCount = 30;
        private const string FilePath = "Plugins/HSUIKit/colors.txt";
        private const string StudioPresets = "UserData/Save/ColorPresets.dat";

        public static readonly Color[] Slots = new Color[SlotCount];
        public static readonly bool[] Filled = new bool[SlotCount];
        private static int _mode;
        private static bool _loaded;

        public static int Mode { get { Load(); return _mode; } }

        public static void SetMode(int mode)
        {
            Load();
            if (_mode == mode) return;
            _mode = mode;
            Save();
        }

        public static void Store(int index, Color c)
        {
            Load();
            Slots[index] = c;
            Filled[index] = true;
            Save();
        }

        public static void Clear(int index)
        {
            Load();
            Filled[index] = false;
            Save();
        }

        private static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(FilePath))
                {
                    if (SeedFromStudio()) Save();
                    return;
                }
                string[] lines = File.ReadAllLines(FilePath);
                for (int i = 0; i < lines.Length; i++)
                {
                    int eq = lines[i].IndexOf('=');
                    if (eq <= 0) continue;
                    string key = lines[i].Substring(0, eq).Trim();
                    string value = lines[i].Substring(eq + 1).Trim();
                    int n;
                    if (key == "mode")
                    {
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) _mode = n;
                    }
                    else if (key.StartsWith("slot.") && int.TryParse(key.Substring(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)
                             && n >= 0 && n < SlotCount && value.Length > 0)
                    {
                        Slots[n] = Theme.Hex(value);
                        Filled[n] = true;
                    }
                }
            }
            catch (System.Exception ex) { Log.Write("KitColorStore.Load failed: " + ex.Message); }
        }

        // Studio stores 48 slots as 4 doubles each (alpha inverted); unused slots are opaque white.
        private static bool SeedFromStudio()
        {
            if (!File.Exists(StudioPresets)) return false;
            int next = 0;
            using (FileStream fs = new FileStream(StudioPresets, FileMode.Open, FileAccess.Read))
            using (BinaryReader br = new BinaryReader(fs))
            {
                for (int i = 0; i < 48 && next < SlotCount && fs.Position + 32 <= fs.Length; i++)
                {
                    Color c = new Color((float)br.ReadDouble(), (float)br.ReadDouble(), (float)br.ReadDouble(), 1f - (float)br.ReadDouble());
                    if (c.r > 0.999f && c.g > 0.999f && c.b > 0.999f && c.a > 0.999f) continue;
                    Slots[next] = c;
                    Filled[next] = true;
                    next++;
                }
            }
            return next > 0;
        }

        private static void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# HSUIKit colour picker: saved colours (slot.N = #RRGGBBAA) and last mode.");
                sb.AppendLine("mode = " + _mode.ToString(CultureInfo.InvariantCulture));
                for (int i = 0; i < SlotCount; i++)
                {
                    if (Filled[i]) sb.AppendLine("slot." + i.ToString(CultureInfo.InvariantCulture) + " = " + Theme.ToHex(Slots[i]));
                }
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch (System.Exception ex) { Log.Write("KitColorStore.Save failed: " + ex.Message); }
        }
    }
}
