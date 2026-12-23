using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SDG.Unturned;
using Steamworks;

namespace BetterUnturnedMaps.Core
{
    /// <summary>Steam Workshop helpers: subscribe through Unturned (which loads the assets live), state, titles.</summary>
    public static class WorkshopApi
    {
        public enum Status { Unknown, NotSubscribed, Queued, Downloading, Installed, Loaded }

        private static readonly MethodInfo findOrigin = AccessTools.Method(typeof(Assets), "FindWorkshopFileOrigin");
        private static readonly Dictionary<ulong, string> titles = new Dictionary<ulong, string>();
        private static readonly Dictionary<ulong, ulong[]> children = new Dictionary<ulong, ulong[]>();
        private static readonly HashSet<ulong> queried = new HashSet<ulong>();
        private static readonly HashSet<ulong> subscribedByUs = new HashSet<ulong>();
        private static CallResult<SteamUGCQueryCompleted_t> queryResult;
        private static UGCQueryHandle_t queryHandle = UGCQueryHandle_t.Invalid;
        private static readonly List<ulong> pendingQuery = new List<ulong>();

        public static bool Available => Collab.Net.SteamNet.Available;

        public static string Url(ulong id) => "https://steamcommunity.com/sharedfiles/filedetails/?id=" + id;

        public static string Title(ulong id)
        {
            if (titles.TryGetValue(id, out var t) && !string.IsNullOrEmpty(t)) return t;
            RequestDetails(id);
            return "Workshop item " + id;
        }

        /// <summary>Items this Workshop item lists as required (e.g. a map's object packs). Null until known.</summary>
        public static ulong[] Children(ulong id)
        {
            if (children.TryGetValue(id, out var c)) return c;
            RequestDetails(id);
            return null;
        }

        public static void RequestDetails(ulong id)
        {
            if (id == 0 || queried.Contains(id)) return;
            queried.Add(id);
            pendingQuery.Add(id);
        }

        /// <summary>Call every frame: batches title/children lookups into one Steam query at a time.</summary>
        public static void Pump()
        {
            if (pendingQuery.Count == 0 || !Available || queryHandle != UGCQueryHandle_t.Invalid) return;
            try
            {
                var ids = pendingQuery.Take(50).ToArray();
                pendingQuery.RemoveRange(0, ids.Length);
                var arr = ids.Select(x => new PublishedFileId_t(x)).ToArray();
                queryHandle = SteamUGC.CreateQueryUGCDetailsRequest(arr, (uint)arr.Length);
                SteamUGC.SetReturnChildren(queryHandle, true);
                var call = SteamUGC.SendQueryUGCRequest(queryHandle);
                if (queryResult == null) queryResult = CallResult<SteamUGCQueryCompleted_t>.Create(OnQuery);
                queryResult.Set(call);
            }
            catch (Exception e)
            {
                Log.Exception(e, "Workshop details query");
                queryHandle = UGCQueryHandle_t.Invalid;
            }
        }

        private static void OnQuery(SteamUGCQueryCompleted_t r, bool ioFailure)
        {
            try
            {
                if (!ioFailure && r.m_eResult == EResult.k_EResultOK)
                {
                    for (uint i = 0; i < r.m_unNumResultsReturned; i++)
                    {
                        if (!SteamUGC.GetQueryUGCResult(r.m_handle, i, out var d)) continue;
                        ulong id = d.m_nPublishedFileId.m_PublishedFileId;
                        titles[id] = d.m_rgchTitle;
                        if (d.m_unNumChildren > 0)
                        {
                            var kids = new PublishedFileId_t[d.m_unNumChildren];
                            if (SteamUGC.GetQueryUGCChildren(r.m_handle, i, kids, d.m_unNumChildren))
                                children[id] = kids.Select(k => k.m_PublishedFileId).ToArray();
                        }
                        else
                        {
                            children[id] = Array.Empty<ulong>();
                        }
                    }
                }
            }
            finally
            {
                try { SteamUGC.ReleaseQueryUGCRequest(r.m_handle); } catch { }
                queryHandle = UGCQueryHandle_t.Invalid;
            }
        }

        public static Status GetStatus(ulong id)
        {
            if (!Available) return Status.Unknown;
            if (IsLoaded(id)) return Status.Loaded;
            var s = (EItemState)SteamUGC.GetItemState(new PublishedFileId_t(id));
            if ((s & EItemState.k_EItemStateDownloading) != 0) return Status.Downloading;
            if ((s & EItemState.k_EItemStateDownloadPending) != 0) return Status.Queued;
            if ((s & EItemState.k_EItemStateInstalled) != 0) return Status.Installed;
            if ((s & EItemState.k_EItemStateSubscribed) != 0 || subscribedByUs.Contains(id)) return Status.Queued;
            return Status.NotSubscribed;
        }

        /// <summary>0..1 download progress, or -1 if unknown.</summary>
        public static float Progress(ulong id)
        {
            try
            {
                if (SteamUGC.GetItemDownloadInfo(new PublishedFileId_t(id), out var done, out var total) && total > 0) return (float)done / total;
            }
            catch { }
            return -1f;
        }

        /// <summary>True once Unturned has an asset origin for this Workshop item (its assets are loaded).</summary>
        public static bool IsLoaded(ulong id)
        {
            try { return findOrigin?.Invoke(null, new object[] { id }) != null; }
            catch { return false; }
        }

        /// <summary>Subscribe through Unturned: Steam downloads it and the game loads its assets when installed.</summary>
        public static bool Subscribe(ulong id)
        {
            if (!Available || id == 0) return false;
            try
            {
                Provider.provider.workshopService.setSubscribed(id, true);
                subscribedByUs.Add(id);
                Log.Info("Subscribed to Workshop item " + id + " for missing map assets");
                return true;
            }
            catch (Exception e)
            {
                Log.Exception(e, "Subscribe " + id);
                return false;
            }
        }

        public static void OpenPage(ulong id)
        {
            try { SteamFriends.ActivateGameOverlayToWebPage(Url(id)); }
            catch { UnityEngine.Application.OpenURL(Url(id)); }
        }
    }
}
