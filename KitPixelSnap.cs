using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace HSUIKit
{
    // Moves a shape's mesh edges onto the screen-pixel grid. Layout works in canvas units, and a canvas
    // scale other than 1 (HSUS "neo" UI scale, theme uiScale) or a split that doesn't divide evenly puts
    // most edges between pixels: the window corner is on the grid but what's inside it isn't. Bilinear
    // sprites and soft-edged meshes then show the background through, as 1 px gaps and lines that fade or
    // vanish depending on the size. The counterpart of KitTextSnap, for shapes.
    //
    // Edges are rounded on their own, so two neighbours sharing an edge always round to the same pixel.
    // Slice borders keep their width (each vertex follows the edge on its side of the centre). Only the
    // mesh moves: layout, hit areas and clip rects stay as they are.
    //
    // Position is measured from the window's corner, adding up local positions so a running scale tween or
    // scroll glide can't leave a wrong result behind once it settles. Icons (simple images with a sprite),
    // filled images and anything rotated are left alone.
    public class KitPixelSnap : BaseMeshEffect
    {
        private static readonly List<KitPixelSnap> Found = new List<KitPixelSnap>();

        private KitWindow _window;

        protected override void OnTransformParentChanged()
        {
            base.OnTransformParentChanged();
            _window = null;
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive() || vh.currentVertCount == 0) return;
            Graphic g = graphic;
            Image img = g as Image;
            if (img != null && (img.type == Image.Type.Filled || (img.type == Image.Type.Simple && img.sprite != null))) return;

            float s = Kit.ScaleFactor;
            if (s <= 0.0001f) return;
            RectTransform rt = g.rectTransform;
            Rect r = rt.rect;
            if (r.width <= 0f || r.height <= 0f) return;

            Vector2 origin;
            if (!PixelOrigin(rt, s, out origin)) return;

            float x0 = origin.x + r.xMin * s, x1 = origin.x + r.xMax * s;
            float y0 = origin.y + r.yMin * s, y1 = origin.y + r.yMax * s;
            float sx0, sx1, sy0, sy1;
            SnapSpan(x0, x1, out sx0, out sx1);
            SnapSpan(y0, y1, out sy0, out sy1);
            float dl = (sx0 - x0) / s, dr = (sx1 - x1) / s, db = (sy0 - y0) / s, dt = (sy1 - y1) / s;
            if (Mathf.Abs(dl) < 0.001f && Mathf.Abs(dr) < 0.001f && Mathf.Abs(db) < 0.001f && Mathf.Abs(dt) < 0.001f) return;

            Vector2 c = r.center;
            UIVertex v = new UIVertex();
            for (int i = 0; i < vh.currentVertCount; i++)
            {
                vh.PopulateUIVertex(ref v, i);
                v.position.x += v.position.x < c.x ? dl : dr;
                v.position.y += v.position.y < c.y ? db : dt;
                vh.SetUIVertex(v, i);
            }
        }

        // One axis, in pixels. Whole-pixel edges; a span that would round to nothing keeps 1 px, so a thin
        // divider can't disappear at some sizes. The small bias makes float noise around .5 round one way.
        internal static void SnapSpan(float from, float to, out float snappedFrom, out float snappedTo)
        {
            snappedFrom = Mathf.Floor(from + 0.501f);
            snappedTo = Mathf.Floor(to + 0.501f);
            if (snappedTo <= snappedFrom) snappedTo = snappedFrom + 1f;
        }

        // Pixel position of rt's local origin: from the window's corner (which rests on a whole pixel), or the
        // screen for popups and other things outside a window. False if rotated.
        private bool PixelOrigin(RectTransform rt, float s, out Vector2 origin)
        {
            origin = Vector2.zero;
            if (_window == null) _window = GetComponentInParent<KitWindow>();
            if (_window == null)
            {
                if (rt.rotation != Quaternion.identity) return false;
                Vector3 w = rt.position;
                origin = new Vector2(w.x, w.y);
                return true;
            }

            RectTransform root = _window.Rect;
            Vector2 sum = Vector2.zero;
            for (Transform t = rt; t != null && t != root; t = t.parent)
            {
                if (t.localRotation != Quaternion.identity) return false;
                Vector3 p = t.localPosition;
                sum.x += p.x;
                sum.y += p.y + ScrollFraction(t, s);
            }
            Rect wr = root.rect;
            origin = new Vector2((sum.x - wr.xMin) * s, (sum.y - wr.yMin) * s);
            return true;
        }

        // A scroll page rests on whole-pixel offsets (KitScroll), but a mesh can rebuild mid-glide: measure it
        // as if the page had already landed.
        private static float ScrollFraction(Transform t, float s)
        {
            Transform viewport = t.parent;
            if (viewport == null || viewport.parent == null || viewport.GetComponent<RectMask2D>() == null) return 0f;
            ScrollRect sr = viewport.parent.GetComponent<ScrollRect>();
            if (sr == null || sr.content != t) return 0f;
            float y = sr.content.anchoredPosition.y;
            return Mathf.Round(y * s) / s - y;
        }

        // Re-snap every shape under root. A control that only moved keeps its old mesh, so call this after a
        // re-flow. From LateUpdate the rebuild runs after that frame's layout, with the final positions.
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
