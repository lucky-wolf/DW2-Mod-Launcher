namespace DW2ModLauncher.Core.Services.Publishing
{
    /// <summary>
    /// Publishes a local Mod to the Steam Workshop and reports back the Workshop item id, however
    /// that actually happens under the hood. <see cref="SteamworksNetModPublisher"/> (embedding the
    /// Steamworks API directly, the same way DW2 itself does) is the only implementation today, but
    /// this stays an interface on purpose - the previous implementation shelled out to DW2's own
    /// "--ugc-publish" instead, and needed a completely different mechanism (see git history /
    /// docs/workshop-publish.md) to make that work. A future alternative should only ever mean
    /// writing a new class here, not touching anything that calls Publish.
    /// </summary>
    public interface IModPublisher
    {
        ModPublishResult Publish(ModPublishRequest request);

        /// <summary>The item's current visibility on Steam, or null if it can't be determined (Steam not running, item not found, timed out).</summary>
        ModVisibility? GetVisibility(long workshopId);

        /// <summary>
        /// Asks Steam about many items in one go (one Steam round trip per 50). Items Steam did not answer for are left out, and the list is
        /// empty when Steam can't be asked, so a failure never looks like a deletion.
        /// </summary>
        System.Collections.Generic.List<SteamItemStatus> QueryItems(System.Collections.Generic.IReadOnlyList<long> workshopIds);

        /// <summary>
        /// Unsubscribes the logged-in Steam account from a Workshop item. Steam then removes the files itself, possibly some time later.
        /// Returns null when Steam accepted the request, otherwise the reason it did not (Steam not running, not logged in, timed out, refused).
        /// </summary>
        string Unsubscribe(long workshopId);

        /// <summary>
        /// Asks Steam to download a subscribed Workshop item now, ahead of its queue, and waits until Steam reports it installed and idle.
        /// Returns null when Steam took the request and settled, otherwise the reason it did not. Whether the files really changed is for the caller to check.
        /// </summary>
        string DownloadNow(long workshopId);

        /// <summary>
        /// For an item Steam has lost track of: unsubscribes, waits a moment, subscribes again and waits for Steam to install it afresh.
        /// Returns null when the item is installed again, otherwise the reason it is not (the account may then be left unsubscribed).
        /// </summary>
        string Resubscribe(long workshopId);
    }
}
