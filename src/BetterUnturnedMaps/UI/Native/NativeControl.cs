using System;
using System.Reflection;
using HarmonyLib;
using SDG.Unturned;
using UnityEngine;
using UnityEngine.EventSystems;

namespace BetterUnturnedMaps.UI
{
    /// <summary>One of the game's own controls, reused from frame to frame. Only changed values are sent to it.</summary>
    internal sealed class NativeControl
    {
        public enum Kind { Box, Button, Field, Toggle, Slider, Scroll, Image, Label, Glow }

        public readonly ISleekElement Element;
        public readonly Kind Type;
        public bool Used, Clicked, Submitted;
        public string ClickedText, Typed;
        public bool? Switched;
        public float? Dragged;
        public Rect Rect;

        private readonly GameObject gameObject;
        private bool shown = true, enabled = true, bold, outlined;
        private string text;
        private Color? color;
        private TextAnchor? align;
        private Texture texture;
        private float value = float.NaN;
        private bool? on;

        private static PropertyInfo objectOf;
        private static Type objectOfType;

        public NativeControl(Kind type)
        {
            Type = type;
            var g = Glazier.Get();
            switch (type)
            {
                case Kind.Box:
                    var box = g.CreateBox();
                    box.AllowRichText = true;
                    Element = box;
                    break;
                case Kind.Button:
                    var button = g.CreateButton();
                    button.AllowRichText = true;
                    button.OnClicked += _ => { Clicked = true; ClickedText = text; };
                    Element = button;
                    break;
                case Kind.Field:
                    var field = g.CreateStringField();
                    field.MaxLength = 4000;
                    field.TextAlignment = TextAnchor.MiddleLeft;
                    field.OnTextChanged += (_, t) => { Typed = t; NativePanel.LastTyped = this; };
                    field.OnTextSubmitted += _ => Submitted = true;
                    Element = field;
                    break;
                case Kind.Toggle:
                    var toggle = g.CreateToggle();
                    toggle.OnValueChanged += (_, v) => Switched = v;
                    Element = toggle;
                    break;
                case Kind.Slider:
                    var slider = g.CreateSlider();
                    slider.Orientation = ESleekOrientation.HORIZONTAL;
                    slider.OnValueChanged += (_, v) => Dragged = v;
                    Element = slider;
                    break;
                case Kind.Scroll:
                    Element = g.CreateScrollView();
                    break;
                case Kind.Image:
                case Kind.Glow:
                    Element = g.CreateImage();
                    break;
                default:
                    var label = g.CreateLabel();
                    label.AllowRichText = true;
                    Element = label;
                    break;
            }
            if (type != Kind.Field) return;
            if (objectOfType != Element.GetType())
            {
                objectOfType = Element.GetType();
                objectOf = AccessTools.Property(objectOfType, "gameObject");
            }
            gameObject = objectOf?.GetValue(Element) as GameObject;
        }

        public bool Focused
        {
            get
            {
                if (gameObject == null) return NativePanel.LastTyped == this && !Glazier.Get().ShouldGameProcessKeyDown;
                return EventSystem.current != null && EventSystem.current.currentSelectedGameObject == gameObject && !Glazier.Get().ShouldGameProcessKeyDown;
            }
        }

        public void Place(Rect r)
        {
            if (r == Rect) return;
            if (r.x != Rect.x) Element.PositionOffset_X = r.x;
            if (r.y != Rect.y) Element.PositionOffset_Y = r.y;
            // Some controls start with a size of their own, so always send both.
            Element.SizeOffset_X = r.width;
            Element.SizeOffset_Y = r.height;
            Rect = r;
        }

        public void Show(bool show)
        {
            if (shown == show) return;
            shown = show;
            Element.IsVisible = show;
            if (show) return;
            Clicked = Submitted = false;
            Typed = null;
            Switched = null;
            Dragged = null;
        }

        public void SetEnabled(bool e)
        {
            if (enabled == e) return;
            enabled = e;
            if (Element is ISleekButton b) b.IsClickable = e;
            else if (Element is ISleekField f) f.IsClickable = e;
            else if (Element is ISleekToggle t) t.IsInteractable = e;
            else if (Element is ISleekSlider s) s.IsInteractable = e;
        }

        public void SetText(string t)
        {
            if (text == t) return;
            text = t;
            ((ISleekLabel)Element).Text = t ?? "";
        }

        public void SetTextStyle(TextAnchor anchor, bool isBold, Color? tint)
        {
            var l = (ISleekLabel)Element;
            if (align != anchor) { align = anchor; l.TextAlignment = anchor; }
            if (bold != isBold) { bold = isBold; l.FontStyle = isBold ? FontStyle.Bold : FontStyle.Normal; }
            if (color == tint) return;
            color = tint;
            l.TextColor = tint.HasValue ? new SleekColor(tint.Value) : new SleekColor(ESleekTint.FONT);
        }

        /// <summary>Outlined text, like the game's labels that sit straight on the world.</summary>
        public void SetOutlined(bool o)
        {
            if (outlined == o) return;
            outlined = o;
            ((ISleekLabel)Element).TextContrastContext = o ? ETextContrastContext.ColorfulBackdrop : ETextContrastContext.Default;
        }

        public void SetImage(Texture t, Color tint)
        {
            var i = (ISleekImage)Element;
            if (texture != t) { texture = t; i.Texture = t; }
            if (color == tint) return;
            color = tint;
            i.TintColor = tint;
        }

        public void SetOn(bool v)
        {
            if (on == v) return;
            on = v;
            ((ISleekToggle)Element).Value = v;
        }

        public void SetValue(float v)
        {
            if (value == v) return;
            value = v;
            ((ISleekSlider)Element).Value = v;
        }

        // The player changed it themselves, so the control already shows this.
        public void Remember(string t) => text = t;
        public void Remember(bool v) => on = v;
        public void Remember(float v) => value = v;
    }
}
