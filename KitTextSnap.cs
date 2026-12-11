using UnityEngine;
using UnityEngine.UI;

namespace HSUIKit
{
    // Moves a Text's glyph quads so they start on the screen-pixel grid. Labels centred in boxes
    // whose height doesn't divide evenly around the line land half a pixel off (21 of 27 showcase
    // labels did), and Unity then smears every glyph across two pixel rows - text looked blurry next
    // to other UIs. Canvas.pixelPerfect did NOT fix it (measured). Glyph positions are integer
    // relative to each other, so snapping the first vertex snaps them all.
    // Runs whenever the text rebuilds; Resnap() re-runs it after something rescales (open animations).
    public class KitTextSnap : BaseMeshEffect
    {
        private static readonly System.Collections.Generic.List<KitTextSnap> Found = new System.Collections.Generic.List<KitTextSnap>();

        private KitWindow _window;

        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            _window = null;
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive() || vh.currentVertCount == 0) return;
            UIVertex v = new UIVertex();
            vh.PopulateUIVertex(ref v, 0);
            float capShift;
            Vector3 line = CapCentreShift(v.position.y, out capShift) ? new Vector3(0f, capShift, 0f)
                : Kit.Unity6 ? new Vector3(0f, Unity6LineShift(), 0f) : Vector3.zero;
            Vector3 p0 = v.position + line;
            Vector3 d = line;
            if (_window == null) _window = GetComponentInParent<KitWindow>();
            if (_window != null)
            {
                // Measured from the window's corner in its own (unanimated) space: windows rest on whole
                // pixels, so this is right at full size even when built mid open-animation - no
                // half-pixel jump when the animation ends.
                RectTransform wr = _window.Rect;
                Vector3 lp = wr.InverseTransformPoint(transform.TransformPoint(p0));
                float s = Kit.ScaleFactor;
                float px = (lp.x - wr.rect.xMin) * s, py = (lp.y - wr.rect.yMin) * s;
                float dx = RoundPx(px) - px, dy = RoundPx(py) - py;
                if (Mathf.Abs(dx) >= 0.01f || Mathf.Abs(dy) >= 0.01f)
                    d += transform.InverseTransformVector(wr.TransformVector(new Vector3(dx / s, dy / s, 0f)));
            }
            else
            {
                Vector3 w = transform.TransformPoint(p0);
                float dx = RoundPx(w.x) - w.x, dy = RoundPx(w.y) - w.y;
                if (Mathf.Abs(dx) >= 0.01f || Mathf.Abs(dy) >= 0.01f)
                    d += transform.InverseTransformVector(new Vector3(dx, dy, 0f));
            }
            if (Mathf.Abs(d.x) < 0.0001f && Mathf.Abs(d.y) < 0.0001f) return;
            for (int i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref v, i);
                v.position += d;
                vh.SetUIVertex(v, i);
            }
        }

        // Whole pixel for a position. 5.3 keeps Mathf.Round. On Unity 6 a label on an odd-height row sits exactly
        // on a half pixel, and Mathf.Round rounds halves to the even pixel - labels in neighbouring rows went up
        // or down depending on where the row was. Halves always go up there.
        private static float RoundPx(float x)
        {
            return Kit.Unity6 ? Mathf.Floor(x + 0.5f) : Mathf.Round(x);
        }

        // Unity 6 lays legacy Text out differently from 5.3 (measured on 6000.3 against 5.3.5): middle- and
        // lower-aligned lines land 1-4 px lower, and halves round relative to the pivot instead of the rect's
        // bottom. Glyphs sit the same way inside a line and lines are the same distance apart in both, so moving
        // the lines is enough. This returns how far (local units) to move the mesh so the first line's top lands
        // where 5.3 puts it, with n lines spaced `pitch` apart:
        //   upper  - at the rect's top
        //   middle - floor((height + n * pitch) / 2) above the rect's bottom
        //   lower  - n * pitch above the rect's bottom
        // Matched 5.3 on all 264 measured cases (Arial and Segoe UI 10-20 px, all three alignments, odd and even
        // heights, one and two lines). Reads the generator this rebuild already filled; the one-line pitch is
        // measured once per font/size/style and cached.
        private float Unity6LineShift()
        {
            Text t = graphic as Text;
            if (t == null) return 0f;
            float ppu = t.pixelsPerUnit;
            if (ppu <= 0.0001f) return 0f;
            System.Collections.Generic.IList<UILineInfo> lines = t.cachedTextGenerator.lines;
            int n = lines.Count;
            if (n == 0) return 0f;
            float pitch = n > 1 ? lines[0].topY - lines[1].topY : LinePitch(t, ppu);
            if (pitch <= 0f) return 0f;
            Rect r = t.rectTransform.rect;
            float h = r.height * ppu;
            float total = n * pitch;
            float top;
            switch (t.alignment)
            {
                case TextAnchor.UpperLeft:
                case TextAnchor.UpperCenter:
                case TextAnchor.UpperRight:
                    top = h;
                    break;
                case TextAnchor.MiddleLeft:
                case TextAnchor.MiddleCenter:
                case TextAnchor.MiddleRight:
                    top = Mathf.Floor((h + total) * 0.5f + 0.001f);
                    break;
                default:
                    top = total;
                    break;
            }
            return (r.yMin * ppu + top - lines[0].topY) / ppu;
        }

        // One line, centred vertically: the capital letters are centred in the rect. Unity centres the whole line
        // box instead, which includes the room above capitals kept for accents, so labels in buttons, tabs and rows
        // sat 1-2 px low on both engines. Same rule on 5.3 and Unity 6, so both look the same. meshY0 is the first
        // vertex's y in the mesh (it carries Text's own rounding offset).
        private bool CapCentreShift(float meshY0, out float shift)
        {
            shift = 0f;
            Text t = graphic as Text;
            if (t == null) return false;
            if (t.alignment != TextAnchor.MiddleLeft && t.alignment != TextAnchor.MiddleCenter && t.alignment != TextAnchor.MiddleRight) return false;
            float ppu = t.pixelsPerUnit;
            if (ppu <= 0.0001f) return false;
            TextGenerator gen = t.cachedTextGenerator;
            System.Collections.Generic.IList<UILineInfo> lines = gen.lines;
            if (lines.Count != 1) return false;
            System.Collections.Generic.IList<UIVertex> gv = gen.verts;
            if (gv.Count == 0) return false;
            float capOff, capH;
            if (!CapMetrics(t, ppu, out capOff, out capH)) return false;
            float roundOff = meshY0 - gv[0].position.y / ppu;
            float capTop = (lines[0].topY - capOff) / ppu + roundOff;
            float want = t.rectTransform.rect.center.y + capH * 0.5f / ppu;
            shift = want - capTop;
            return true;
        }

        private struct Cap { public float Off, H; }
        private static readonly System.Collections.Generic.Dictionary<long, Cap> Caps = new System.Collections.Generic.Dictionary<long, Cap>();
        private static TextGenerator _capGen;

        // Where a capital H sits in a line of this font/size/style, in generator pixels: Off = from the line's top
        // to the top of the H, H = its height. Measured once per font/size/style and cached.
        private static bool CapMetrics(Text t, float ppu, out float off, out float h)
        {
            off = h = 0f;
            Font f = t.font;
            if (f == null) return false;
            long key = ((long)f.GetInstanceID() << 32)
                ^ ((long)(t.fontSize & 0xFF) << 24) ^ ((long)((int)t.fontStyle & 0x3) << 22)
                ^ ((long)(Mathf.RoundToInt(t.lineSpacing * 100f) & 0x7FF) << 11) ^ (long)(Mathf.RoundToInt(ppu * 100f) & 0x7FF);
            Cap c;
            if (!Caps.TryGetValue(key, out c))
            {
                c.Off = c.H = 0f;
                if (_capGen == null) _capGen = new TextGenerator();
                TextGenerationSettings s = t.GetGenerationSettings(new Vector2(1000f, 1000f));
                s.horizontalOverflow = HorizontalWrapMode.Overflow;
                s.verticalOverflow = VerticalWrapMode.Overflow;
                s.resizeTextForBestFit = false;
                s.richText = false;
                s.textAnchor = TextAnchor.UpperLeft;
                _capGen.Populate("H", s);
                System.Collections.Generic.IList<UIVertex> v = _capGen.verts;
                System.Collections.Generic.IList<UILineInfo> l = _capGen.lines;
                if (v.Count >= 4 && l.Count > 0)
                {
                    float top = float.MinValue, bottom = float.MaxValue;
                    for (int i = 0; i < 4; i++) { top = Mathf.Max(top, v[i].position.y); bottom = Mathf.Min(bottom, v[i].position.y); }
                    c.Off = l[0].topY - top;
                    c.H = top - bottom;
                }
                Caps[key] = c;
                if (c.H <= 0f) Log.Write("KitTextSnap: no capital height for " + f.name + " " + t.fontSize + ", label centring left as is.");
            }
            off = c.Off;
            h = c.H;
            return h > 0f;
        }

        private static readonly System.Collections.Generic.Dictionary<long, float> Pitches = new System.Collections.Generic.Dictionary<long, float>();
        private static TextGenerator _pitchGen;

        // Distance between two lines of this text's font/size/style/spacing, in pixels: an empty two-line layout
        // (no glyphs, so nothing is added to the font texture during the rebuild).
        private static float LinePitch(Text t, float ppu)
        {
            Font f = t.font;
            if (f == null) return 0f;
            long key = ((long)f.GetInstanceID() << 32)
                ^ ((long)(t.fontSize & 0xFF) << 24) ^ ((long)((int)t.fontStyle & 0x3) << 22)
                ^ ((long)(Mathf.RoundToInt(t.lineSpacing * 100f) & 0x7FF) << 11) ^ (long)(Mathf.RoundToInt(ppu * 100f) & 0x7FF);
            float pitch;
            if (Pitches.TryGetValue(key, out pitch)) return pitch;
            if (_pitchGen == null) _pitchGen = new TextGenerator();
            TextGenerationSettings s = t.GetGenerationSettings(new Vector2(1000f, 1000f));
            s.horizontalOverflow = HorizontalWrapMode.Overflow;
            s.verticalOverflow = VerticalWrapMode.Overflow;
            s.resizeTextForBestFit = false;
            s.richText = false;
            _pitchGen.Populate("\n", s);
            System.Collections.Generic.IList<UILineInfo> lines = _pitchGen.lines;
            pitch = lines.Count > 1 ? lines[0].topY - lines[1].topY : 0f;
            Pitches[key] = pitch;
            if (pitch <= 0f) Log.Write("KitTextSnap: no line pitch for " + f.name + " " + t.fontSize + ", Unity 6 line placement left as is.");
            return pitch;
        }

        // Rebuild every snapped label under root (call once a scale/position animation settles).
        public static void Resnap(Transform root)
        {
            if (root == null) return;
            Found.Clear();
            root.GetComponentsInChildren(false, Found);
            for (int i = 0; i < Found.Count; i++)
            {
                if (Found[i].graphic != null) Found[i].graphic.SetVerticesDirty();
            }
            Found.Clear();
        }
    }
}
