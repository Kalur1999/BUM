using UnityEngine;

namespace BetterUnturnedMaps.Core
{
    /// <summary>
    /// One tool/module of the editor. Each feature owns an optional IMGUI window that the toolbar toggles.
    /// Lifecycle hooks are only called while the level editor is loaded unless stated otherwise.
    /// </summary>
    public abstract class Feature
    {
        public abstract string Id { get; }
        public abstract string Title { get; }
        /// <summary>Short label for the toolbar button. Null hides the feature from the toolbar.</summary>
        public virtual string ToolbarLabel => Title;
        /// <summary>Icon name from UI/Icons.cs.</summary>
        public virtual string Icon => null;
        /// <summary>Toolbar group: 0 people, 1 building, 2 map, 3 help.</summary>
        public virtual int Group => 2;
        /// <summary>One line about the tool. Set = the tool is listed in the Tools window instead of the toolbar.</summary>
        public virtual string About => null;
        /// <summary>Small number on the toolbar button (0 = none).</summary>
        public virtual int Badge => 0;
        /// <summary>Tools that change the map are switched off for view-only guests.</summary>
        public virtual bool EditsMap => false;
        public virtual Vector2 DefaultWindowSize => new Vector2(360, 420);
        /// <summary>Whether the toolbar button is shown in the main menu too (not only in the editor).</summary>
        public virtual bool AvailableInMenu => false;

        public bool WindowOpen;
        public Rect WindowRect;
        internal int WindowId;
        internal Vector2 Scroll;

        internal bool JustOpened;

        /// <summary>Open the window in front of the others.</summary>
        public void Show()
        {
            WindowOpen = JustOpened = true;
        }

        public virtual void OnInit() { }
        public virtual void OnEditorLoaded() { }
        public virtual void OnEditorUnloaded() { }
        /// <summary>Every frame while in editor.</summary>
        public virtual void OnUpdate() { }
        /// <summary>Every frame regardless of scene (menu too).</summary>
        public virtual void OnAlwaysUpdate() { }
        public virtual void OnLateUpdate() { }
        /// <summary>Draw window contents (inside GUI.Window).</summary>
        public virtual void DrawWindow() { }
        /// <summary>IMGUI overlay drawn in screen space every OnGUI (labels in world etc.).</summary>
        public virtual void OnOverlayGUI() { }
        /// <summary>Called every frame (editor only) to queue RuntimeGizmos.</summary>
        public virtual void OnDrawGizmos() { }

        /// <summary>True when this feature currently owns mouse input in the world (vanilla tools should ignore clicks).</summary>
        public virtual bool CapturesWorldMouse => false;
    }
}
