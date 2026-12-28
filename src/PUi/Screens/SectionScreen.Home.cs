using System;
using PUi.Core;
using PUi.Gfx;
using PUi.Theme;
using SkiaSharp;

namespace PUi.Screens
{
    /// <summary>
    /// The top of the home of a section that can be searched (TV, films): its name and the magnifier that opens its own search. On the TV and on a tablet in landscape it scrolls with the
    /// page; on a phone and a tablet in portrait it is in the fixed header.
    /// </summary>
    public abstract partial class SectionScreen
    {
        /// <summary>The magnifier. The screens that have one put it in Content (after everything else) and open their search in Activate.</summary>
        protected readonly Focusable Magnifier = new Focusable { Id = "search", Group = "search", FocusScale = 1.08f };
        private Focusable _belowMagnifier;

        private bool HeaderIsFixed { get { return Ctx.Compact && !Ctx.Style.SideRail; } }

        /// <summary>Puts the magnifier in its place. Returns where the page starts under it.</summary>
        protected float LayoutHome()
        {
            if (HeaderIsFixed) { Magnifier.R = Ctx.Style.HeaderSearchBox; return Ctx.Style.Main.Top; }
            if (Ctx.Compact)
            {
                var st = Ctx.Style;
                Magnifier.R = new SKRect(st.HomeR - st.HeaderBtn, st.HeaderCy - st.HeaderBtn / 2, st.HomeR, st.HeaderCy + st.HeaderBtn / 2);
                return Magnifier.R.Bottom + 16;
            }
            float right = Tokens.MainLeft + Tokens.MainWidth;
            Magnifier.R = new SKRect(right - 64, 56, right, 120);
            return 152;
        }

        /// <summary>The name of the section, beside the magnifier (a phone's TV page has the logo there).</summary>
        protected void DrawHomeTitle(SKCanvas c, string title)
        {
            float size = !Ctx.Compact ? 42 : Ctx.Style.Phone ? 28 : 32;
            Ctx.Gx.DrawText(c, title, Ctx.Compact ? Ctx.Style.HomeL : Tokens.MainLeft, Ctx.Gx.Baseline(Magnifier.R.Top, Magnifier.R.Height, size, 800), size, 800, Tokens.Text, -size * 0.02f);
        }

        protected void DrawMagnifier(SKCanvas c, double now)
        {
            Cards.Card(Ctx, c, Magnifier, Magnifier.R.Height / 2, now, "magnifier", 0.08f, Tokens.White(0.14f), 1, 16, 40, (cv, g, r, f) =>
                g.DrawIcon(cv, Icons.Search, (r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2, Ctx.Compact ? 22 : 28, Tokens.TextA(0.86f), 2f), null);
        }

        /// <summary>Down from the magnifier goes back to where it was reached from; left, to the menu.</summary>
        private bool HandleMagnifier(Input.UiKey key, double now)
        {
            if (Focused != Magnifier) return false;
            if (key == Input.UiKey.Left && !BottomBar) { FocusRail(now); return true; }
            if (key != Input.UiKey.Down) return key == Input.UiKey.Left || key == Input.UiKey.Right || key == Input.UiKey.Up;
            var to = _belowMagnifier != null && Content.Contains(_belowMagnifier) ? _belowMagnifier : FirstFocusable();
            if (to != null && to != Magnifier) SetFocus(to, now);
            else if (BottomBar) FocusRail(now);
            return true;
        }
    }
}
