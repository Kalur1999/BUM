using System;
using BetterUnturnedMaps.UI;
using SDG.Unturned;
using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>The vanilla move arrows, usable on things that do not have them.</summary>
    public sealed class MoveHandle
    {
        private readonly TransformHandles handles = new TransformHandles();
        private readonly Action begin, end;
        private bool hover;
        public bool Dragging { get; private set; }
        private bool shown;

        /// <summary>moved gets the distance from where the drag began.</summary>
        public MoveHandle(Action begin, Action<Vector3> moved, Action end)
        {
            this.begin = begin;
            this.end = end;
            handles.OnTranslatedAndRotated += (delta, rotation, pivot, turn) => moved(delta);
            handles.SetPreferredMode(TransformHandles.EMode.Position);
        }

        public bool WantsMouse => shown && (hover || Dragging);

        /// <summary>Call every frame. show = false hides the arrows and ends a drag.</summary>
        public void Update(bool show, Vector3 pivot)
        {
            if (Dragging && (!show || Input.GetMouseButtonUp(0)))
            {
                handles.MouseUp();
                Dragging = false;
                end();
            }
            shown = show;
            if (!show || EditorApi.IsFlying)
            {
                hover = false;
                return;
            }
            var ray = EditorApi.CursorRay;
            if (!Dragging) handles.SetPreferredPivot(pivot, Quaternion.identity);
            hover = !Gui.MouseOverOurWindows && handles.Raycast(ray);
            handles.snapPositionInterval = EditorObjects.snapTransform;
            handles.wantsToSnap = Input.GetKey(ControlsSettings.snap);
            if (hover && !Dragging && Input.GetMouseButtonDown(0))
            {
                begin();
                handles.MouseDown(ray);
                Dragging = true;
            }
            else if (Dragging) handles.MouseMove(ray);
            handles.Render(ray);
        }
    }
}
