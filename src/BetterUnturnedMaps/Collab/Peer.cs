using System.Collections.Generic;
using BetterUnturnedMaps.Collab.Net;
using UnityEngine;

namespace BetterUnturnedMaps.Collab
{
    public enum PeerState : byte
    {
        Handshake = 0,
        Transferring = 1,
        Loading = 2,
        Ready = 3,
    }

    public sealed class Peer
    {
        public short Id;
        public string Name = "?";
        public Color Color = Color.white;
        public PeerState State;
        public bool IsSelf;
        /// <summary>False = this person can only look around. Decided by the host.</summary>
        public bool CanEdit = true;

        // Host-side only
        public Connection Conn;
        /// <summary>While the host prepares this peer's map snapshot, frames are buffered here.</summary>
        public List<byte[]> PendingFrames;

        // Presence
        public Vector3 CamPos;
        public Quaternion CamRot = Quaternion.identity;
        public Vector3 CursorPos;
        public bool HasCursor;
        /// <summary>Radius of the brush they hold (0 = none) and how much of it is full strength.</summary>
        public float BrushRadius, BrushFalloff;
        /// <summary>Cursor position eased towards CursorPos for drawing.</summary>
        public Vector3 CursorShown;
        /// <summary>Host-side: parts of the map where this view-only guest's changes were refused and must be sent back.</summary>
        public readonly HashSet<string> Refused = new HashSet<string>();
        public float RefusedAt;
        public string Activity = "";
        public float LastPresenceTime;
        public int OpsSent;
        /// <summary>Host-side: what the map download of this peer is doing (null when done).</summary>
        public string TransferText;

        public static readonly Color[] Palette =
        {
            new Color(0.30f, 0.69f, 1.00f),
            new Color(1.00f, 0.55f, 0.25f),
            new Color(0.27f, 0.84f, 0.91f),
            new Color(0.95f, 0.40f, 0.75f),
            new Color(1.00f, 0.90f, 0.30f),
            new Color(0.60f, 0.50f, 1.00f),
            new Color(0.95f, 0.95f, 0.95f),
            new Color(1.00f, 0.35f, 0.35f),
        };
    }
}
