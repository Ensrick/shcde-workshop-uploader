using System.Diagnostics;
using System.Globalization;
using Steamworks;

namespace ShcdeWorkshopUploader;

/// <summary>Ends a Steam run: the message is printed and the code becomes the exit code.</summary>
internal sealed class StopException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>Everything that talks to Steam. Only reached after <see cref="Plan.Build"/> succeeded.</summary>
internal static class SteamRunner
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SubmitTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan Pump = TimeSpan.FromMilliseconds(100);
    private static volatile bool s_cancelled;

    public static int Run(Plan plan)
    {
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; s_cancelled = true; };

        string appId = plan.AppId.ToString(CultureInfo.InvariantCulture);
        Console.WriteLine($"Steam: initializing (app {appId})");
        Environment.SetEnvironmentVariable("SteamAppId", appId);
        Environment.SetEnvironmentVariable("SteamGameId", appId);

        ESteamAPIInitResult init;
        string err;
        try
        {
            init = SteamAPI.InitEx(out err);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            Console.Error.WriteLine($"Error: cannot load steam_api64.dll next to the exe: {ex.Message}");
            return ExitCodes.SteamInit;
        }
        if (init != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
        {
            Console.Error.WriteLine($"Error: SteamAPI init failed ({init}): {err}");
            if (init == ESteamAPIInitResult.k_ESteamAPIInitResult_NoSteamClient)
                Console.Error.WriteLine("Steam is not running (or not logged in). Start Steam, log in, and run again.");
            return ExitCodes.SteamInit;
        }

        try
        {
            CSteamID me = SteamUser.GetSteamID();
            Console.WriteLine($"Steam: logged in as {SteamFriends.GetPersonaName()} ({me.m_SteamID})");
            return plan.Mode switch
            {
                Mode.Query => ListPublished(plan, me),
                Mode.Insert => Create(plan),
                Mode.Delete => Delete(plan, me),
                _ => UpdateExisting(plan, me),
            };
        }
        catch (StopException stop)
        {
            Console.WriteLine(stop.Message);
            return stop.Code;
        }
        finally
        {
            SteamAPI.Shutdown();
            if (plan.Verbose) Console.WriteLine("Steam: shut down");
        }
    }

    // ---------------------------------------------------------------- modes

    private static int ListPublished(Plan plan, CSteamID me)
    {
        var app = new AppId_t(plan.AppId);
        var items = new List<SteamUGCDetails_t>();
        uint seen = 0;
        for (uint page = 1; page <= 100; page++)
        {
            UGCQueryHandle_t h = SteamUGC.CreateQueryUserUGCRequest(me.GetAccountID(), EUserUGCList.k_EUserUGCList_Published,
                EUGCMatchingUGCType.k_EUGCMatchingUGCType_All, EUserUGCListSortOrder.k_EUserUGCListSortOrder_CreationOrderDesc, app, app, page);
            if (h == UGCQueryHandle_t.Invalid) throw new StopException(ExitCodes.Failed, "Result: Fail (Steam refused to create the query)");
            try
            {
                SteamUGC.SetAllowCachedResponse(h, 0);
                var r = Await<SteamUGCQueryCompleted_t>(SteamUGC.SendQueryUGCRequest(h), CallTimeout, "query of published items", out bool io);
                if (io || r.m_eResult != EResult.k_EResultOK)
                    throw new StopException(ExitCodes.Failed, $"Result: {ResultText(r.m_eResult, io)} (query of published items)");
                for (uint i = 0; i < r.m_unNumResultsReturned; i++)
                    if (SteamUGC.GetQueryUGCResult(h, i, out var d)) items.Add(d);
                seen += r.m_unNumResultsReturned;
                if (r.m_unNumResultsReturned == 0 || seen >= r.m_unTotalMatchingResults) break;
            }
            finally
            {
                SteamUGC.ReleaseQueryUGCRequest(h);
            }
        }

        Console.WriteLine($"Published items for app {plan.AppId}: {items.Count}");
        foreach (var d in items)
        {
            string extra = d.m_eResult != EResult.k_EResultOK ? $"  [{EResultName(d.m_eResult)}]" : d.m_bBanned ? "  [banned]" : "";
            Console.WriteLine($"  {d.m_nPublishedFileId.m_PublishedFileId,-12} {VisibilityName(d.m_eVisibility),-11} {d.m_rgchTitle}{extra}");
        }
        Console.WriteLine($"Result: OK ({items.Count} items)");
        return ExitCodes.Ok;
    }

    private static int Create(Plan plan)
    {
        if (plan.DryRun) return DryRunStop("item 0", "CreateItem not called");
        Console.WriteLine("Creating a new item");
        var r = Await<CreateItemResult_t>(SteamUGC.CreateItem(new AppId_t(plan.AppId), EWorkshopFileType.k_EWorkshopFileTypeCommunity),
            CallTimeout, "creation of a new item", out bool io);
        if (io || r.m_eResult != EResult.k_EResultOK)
        {
            Console.WriteLine($"Result: {ResultText(r.m_eResult, io)} item 0 (create failed)");
            return ExitCodes.Failed;
        }
        ulong id = r.m_nPublishedFileId.m_PublishedFileId;
        Console.WriteLine($"Created item {id}");
        if (r.m_bUserNeedsToAcceptWorkshopLegalAgreement) WarnLegalAgreement();
        return Update(plan, id);
    }

    private static int UpdateExisting(Plan plan, CSteamID me)
    {
        CheckOwnedItem(plan, me);
        if (plan.DryRun) return DryRunStop($"item {plan.ItemId}", "StartItemUpdate not called");
        return Update(plan, plan.ItemId);
    }

    private static int Delete(Plan plan, CSteamID me)
    {
        CheckOwnedItem(plan, me);
        if (plan.DryRun) return DryRunStop($"item {plan.ItemId}", "DeleteItem not called");
        Console.WriteLine($"Deleting item {plan.ItemId}");
        var r = Await<DeleteItemResult_t>(SteamUGC.DeleteItem(new PublishedFileId_t(plan.ItemId)), CallTimeout,
            $"deletion of item {plan.ItemId}", out bool io);
        bool ok = !io && r.m_eResult == EResult.k_EResultOK;
        Console.WriteLine($"Result: {ResultText(r.m_eResult, io)} item {plan.ItemId}");
        return ok ? ExitCodes.Ok : ExitCodes.Failed;
    }

    // ---------------------------------------------------------------- update path

    private static int Update(Plan plan, ulong itemId)
    {
        var item = new PublishedFileId_t(itemId);
        Console.WriteLine($"Updating item {itemId}");
        if (plan.Title != null) Console.WriteLine($"  title -> {plan.Title}");

        UGCUpdateHandle_t h = SteamUGC.StartItemUpdate(new AppId_t(plan.AppId), item);
        if (h == UGCUpdateHandle_t.Invalid)
        {
            Console.WriteLine($"Result: Fail item {itemId} (StartItemUpdate returned an invalid handle)");
            return ExitCodes.Failed;
        }

        var refused = new List<string>();
        void Apply(string field, bool accepted) { if (!accepted) refused.Add(field); }
        if (plan.Title != null) Apply("title", SteamUGC.SetItemTitle(h, plan.Title));
        if (plan.Description != null) Apply("description", SteamUGC.SetItemDescription(h, plan.Description));
        if (plan.ContentDir != null) Apply("content", SteamUGC.SetItemContent(h, plan.ContentDir));
        if (plan.PreviewFile != null) Apply("preview", SteamUGC.SetItemPreview(h, plan.PreviewFile));
        if (plan.Visibility != null) Apply("visibility", SteamUGC.SetItemVisibility(h, (ERemoteStoragePublishedFileVisibility)(int)plan.Visibility.Value));
        if (plan.Tags != null) Apply("tags", SteamUGC.SetItemTags(h, plan.Tags, false));
        if (plan.Metadata != null) Apply("metadata", SteamUGC.SetItemMetadata(h, plan.Metadata));
        if (plan.Language != null) Apply("language", SteamUGC.SetItemUpdateLanguage(h, plan.Language));
        if (refused.Count > 0)
        {
            Console.WriteLine($"Result: Rejected item {itemId} (Steam refused: {string.Join(", ", refused)}; nothing was submitted)");
            return ExitCodes.Failed;
        }

        Console.WriteLine("Submitting update to Steam...");
        var lastStatus = (EItemUpdateStatus)(-1);
        var sincePrint = Stopwatch.StartNew();
        void Progress()
        {
            EItemUpdateStatus st = SteamUGC.GetItemUpdateProgress(h, out ulong done, out ulong total);
            if (st == lastStatus && sincePrint.Elapsed < TimeSpan.FromSeconds(5)) return;
            if (st == lastStatus && total == 0) return;
            string bytes = total > 0 ? $" {done}/{total} bytes ({done * 100 / total}%)" : "";
            Console.WriteLine($"  {StatusName(st)}{bytes}");
            lastStatus = st;
            sincePrint.Restart();
        }
        var r = Await<SubmitItemUpdateResult_t>(SteamUGC.SubmitItemUpdate(h, plan.ChangeNote ?? ""), SubmitTimeout,
            $"update of item {itemId}", out bool io, Progress);
        if (r.m_bUserNeedsToAcceptWorkshopLegalAgreement) WarnLegalAgreement();
        if (io || r.m_eResult != EResult.k_EResultOK)
        {
            Console.WriteLine($"Result: {ResultText(r.m_eResult, io)} item {itemId}");
            return ExitCodes.Failed;
        }
        Console.WriteLine($"Update accepted by Steam: item {itemId}");

        string? depFailure = null;
        foreach (ulong dep in plan.Dependencies)
        {
            var dr = Await<AddUGCDependencyResult_t>(SteamUGC.AddDependency(item, new PublishedFileId_t(dep)), CallTimeout,
                $"dependency {dep} of item {itemId}", out bool dio);
            bool ok = !dio && dr.m_eResult == EResult.k_EResultOK;
            Console.WriteLine($"  dependency {dep}: {ResultText(dr.m_eResult, dio)}");
            if (!ok) depFailure ??= ResultText(dr.m_eResult, dio);
        }
        if (depFailure != null)
        {
            Console.WriteLine($"Result: {depFailure} item {itemId} (update applied; a dependency was not added)");
            return ExitCodes.Failed;
        }

        Console.WriteLine($"Result: OK item {itemId}");
        return ExitCodes.Ok;
    }

    /// <summary>Read-only details query: the item exists, belongs to this app and to the logged-in account.</summary>
    private static void CheckOwnedItem(Plan plan, CSteamID me)
    {
        ulong id = plan.ItemId;
        UGCQueryHandle_t h = SteamUGC.CreateQueryUGCDetailsRequest(new[] { new PublishedFileId_t(id) }, 1);
        if (h == UGCQueryHandle_t.Invalid) throw new StopException(ExitCodes.Failed, $"Result: Fail item {id} (Steam refused to create the details query)");
        try
        {
            SteamUGC.SetAllowCachedResponse(h, 0);
            var r = Await<SteamUGCQueryCompleted_t>(SteamUGC.SendQueryUGCRequest(h), CallTimeout, $"details query of item {id}", out bool io);
            if (io || r.m_eResult != EResult.k_EResultOK)
                throw new StopException(ExitCodes.Failed, $"Result: {ResultText(r.m_eResult, io)} item {id} (details query failed)");
            if (r.m_unNumResultsReturned < 1 || !SteamUGC.GetQueryUGCResult(h, 0, out var d))
                throw new StopException(ExitCodes.Failed, $"Result: FileNotFound item {id} (no details returned)");
            if (d.m_eResult != EResult.k_EResultOK)
                throw new StopException(ExitCodes.Failed, $"Result: {EResultName(d.m_eResult)} item {id} (item not found or not visible to this account)");
            if (d.m_nConsumerAppID.m_AppId != plan.AppId)
                throw new StopException(ExitCodes.Failed, $"Result: Fail item {id} (belongs to app {d.m_nConsumerAppID.m_AppId}, not {plan.AppId})");
            if (d.m_ulSteamIDOwner != me.m_SteamID)
                throw new StopException(ExitCodes.Failed, $"Result: AccessDenied item {id} (owned by {d.m_ulSteamIDOwner}, not the logged-in account {me.m_SteamID})");
            Console.WriteLine($"Item {id}: current title: {d.m_rgchTitle}");
            Console.WriteLine($"Item {id}: current visibility: {VisibilityName(d.m_eVisibility)}");
        }
        finally
        {
            SteamUGC.ReleaseQueryUGCRequest(h);
        }
    }

    // ---------------------------------------------------------------- plumbing

    /// <summary>Waits for one call result, running Steam callbacks every 100 ms.</summary>
    private static T Await<T>(SteamAPICall_t call, TimeSpan timeout, string what, out bool ioFailure, Action? tick = null) where T : struct
    {
        if (call == SteamAPICall_t.Invalid) throw new StopException(ExitCodes.Failed, $"Result: Fail ({what}: Steam did not start the call)");
        bool done = false, io = false;
        T result = default;
        using var cr = CallResult<T>.Create((r, failure) => { result = r; io = failure; done = true; });
        cr.Set(call);
        var sw = Stopwatch.StartNew();
        while (true)
        {
            SteamAPI.RunCallbacks();
            if (done) break;
            if (s_cancelled)
                throw new StopException(ExitCodes.Interrupted, $"Result: Interrupted ({what}; Steam may still finish it)");
            if (sw.Elapsed > timeout)
                throw new StopException(ExitCodes.Timeout, $"Result: Timeout ({what}: no answer after {timeout.TotalMinutes:0} min; Steam may still finish it)");
            tick?.Invoke();
            Thread.Sleep(Pump);
        }
        ioFailure = io;
        return result;
    }

    private static int DryRunStop(string target, string what)
    {
        Console.WriteLine($"Result: DryRun {target} ({what}; nothing was written)");
        return ExitCodes.Ok;
    }

    private static void WarnLegalAgreement() =>
        Console.WriteLine("Warning: this account must accept the Steam Workshop legal agreement before the item can be seen: https://steamcommunity.com/sharedfiles/workshoplegalagreement");

    private static string ResultText(EResult r, bool ioFailure) => ioFailure ? "IOFailure" : EResultName(r);

    private static string EResultName(EResult r) =>
        r == EResult.k_EResultOK ? "OK" : $"{r.ToString().Replace("k_EResult", "")} (EResult {(int)r})";

    private static string StatusName(EItemUpdateStatus s) => s.ToString().Replace("k_EItemUpdateStatus", "");

    private static string VisibilityName(ERemoteStoragePublishedFileVisibility v) =>
        Enum.IsDefined(typeof(Visibility), (int)v) ? ((Visibility)(int)v).ToString() : ((int)v).ToString(CultureInfo.InvariantCulture);
}
