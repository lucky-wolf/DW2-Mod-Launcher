using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DW2ModLauncher.Avalonia.Services;
using DW2ModLauncher.Core;
using DW2ModLauncher.Core.Diagnostics;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services;
using DW2ModLauncher.Core.Services.Publishing;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    // The uploads of a publish, of one mod or several. Steam and GitHub are two queues that run at the same time, one upload each. Everything a publish writes into a
    // mod's folder is written before either queue reads it (PrepareJob), so both send the same files. A mod new to Steam gets its item created
    // first, on the Steam queue: that gives the Workshop id, which goes into the folder, and then the upload and the GitHub release run side by side.
    public partial class MainViewModel
    {
        /// <summary>The waits before trying again after Steam says it is being asked too often. Steam does not say how long its limit lasts, and creating items has been seen to stay refused past a minute.</summary>
        private static readonly int[] RateLimitWaitSeconds = { 30, 60, 120, 240, 480 };

        /// <summary>One mod of a batch, across the first pass and any retries.</summary>
        private sealed class BatchJob
        {
            public PublishPlan Plan;
            public int Row;
            public int Number;
            public int Total;
            /// <summary>No Steam item yet: false from the moment one is created.</summary>
            public bool NewItem;
            public bool Prepared;
            public bool SteamDone;
            public bool GitHubDone;
            /// <summary>The author kept the release that was there, on a mod that also goes to Steam: nothing left to do on GitHub.</summary>
            public bool GitHubDeclined;
            /// <summary>An upload or the preparation was started: a mod that never got that far was not run.</summary>
            public bool Attempted;
            public string PrepareProblem;
            public string SteamProblem;
            public string GitHubProblem;
            /// <summary>What the author should read about a mod that did go out, by channel.</summary>
            public string SteamNote;
            /// <summary>What was done to the Steam page's dependency links; shown beside trouble in a batch, always for a single publish.</summary>
            public string LinkText;
            public bool LinkTrouble;
            /// <summary>What the GitHub release came to, troubled or not.</summary>
            public string GitHubText;
            public string GitHubNote;
            public string PrepareNote;
            public string VersionBefore;
            public string VersionWritten;
            /// <summary>changelog.txt as it was before this publish stamped it, to put back if nothing goes out; null when it was not stamped.</summary>
            public byte[] ChangelogBefore;
            public string ContentFolder;
            public string Description;
            public ReviewCarryOver CarryOver;
            public TaskCompletionSource IdSettled;

            public bool WantsSteam { get { return Plan.Editor.ToSteam; } }
            public bool WantsGitHub { get { return Plan.Editor.ToGitHub; } }
            public bool SteamPending { get { return WantsSteam && !SteamDone; } }
            public bool GitHubPending { get { return WantsGitHub && !GitHubDone && !GitHubDeclined; } }
            public bool Sent { get { return SteamDone || GitHubDone; } }
        }

        /// <summary>One pass over <paramref name="pending"/>, which is in publish order.</summary>
        private async Task RunBatchPassAsync(List<BatchJob> pending, List<PublishStep> order, List<BatchJob> jobs, IBatchGridHandle grid, CancellationToken cancel)
        {
            using SemaphoreSlim steamQueue = new SemaphoreSlim(1);
            using SemaphoreSlim gitHubQueue = new SemaphoreSlim(1);
            foreach (BatchJob job in jobs) job.IdSettled = new TaskCompletionSource();
            foreach (BatchJob job in jobs.Except(pending)) job.IdSettled.SetResult();
            List<Task> running = new List<Task>();
            foreach (BatchJob job in pending)
            {
                List<BatchJob> first = order.Single(s => s.Index == jobs.IndexOf(job)).After.Select(i => jobs[i]).ToList();
                running.Add(RunBatchJobAsync(job, first, steamQueue, gitHubQueue, grid, cancel));
            }
            await Task.WhenAll(running);
            // Only now that nothing is being read: the old-version pins of what went out are dropped.
            foreach (BatchJob job in pending.Where(j => j.Sent && j.CarryOver != null))
            {
                job.CarryOver.PruneOld();
                if (job.CarryOver.Problems.Count > 0)
                {
                    string problem = T("PublishCarryOverFailed", ("Problem", string.Join("\n", job.CarryOver.Problems)));
                    job.PrepareNote = job.PrepareNote == null ? problem : job.PrepareNote + "\n" + problem;
                }
                job.CarryOver = null;
            }
        }

        /// <summary>
        /// Carries what was reviewed about each mod to the version it goes out as, for the whole batch before anything is read: it writes into
        /// other mods' folders too, which may be batch mods. The old records stay until the mod has gone out, so one that does not loses nothing.
        /// </summary>
        private void CarryReviewsForward(IEnumerable<BatchJob> jobs)
        {
            bool changed = false;
            foreach (BatchJob job in jobs)
            {
                PublishDialogViewModel editor = job.Plan.Editor;
                string version = (editor.Version ?? "").Trim();
                job.CarryOver = ReviewCarryOver.Apply(settings, job.Plan.Mod, AllMods.ToList(), job.Plan.IsRepublish ? version : editor.OriginalVersion, version);
                changed |= job.CarryOver.SettingsChanged;
            }
            if (changed) SaveSettings();
        }

        private async Task RunBatchJobAsync(BatchJob job, List<BatchJob> first, SemaphoreSlim steamQueue, SemaphoreSlim gitHubQueue, IBatchGridHandle grid, CancellationToken cancel)
        {
            // A mod a cancelled retry never reaches keeps what the pass before said about it.
            if (cancel.IsCancellationRequested) { job.IdSettled.TrySetResult(); return; }
            job.PrepareProblem = job.SteamProblem = job.GitHubProblem = null;
            try
            {
                RestoreRepublishVersion(job);
                // Only a dependency still waiting for its Workshop id holds this mod back.
                await Task.WhenAll(first.Where(d => d.NewItem && d.SteamPending).Select(d => d.IdSettled.Task));
                Task steam = job.SteamPending ? UploadBatchJobAsync(job, steamQueue, grid, cancel) : Task.CompletedTask;
                if (!job.SteamPending) job.IdSettled.TrySetResult();
                Task gitHub = job.GitHubPending ? ReleaseBatchJobAsync(job, gitHubQueue, grid, cancel) : Task.CompletedTask;
                await Task.WhenAll(steam, gitHub);
                FinishBatchJob(job);
            }
            catch (Exception ex)
            {
                Logger.LogException("Publish " + job.Plan.Mod.DisplayName + " in a batch", ex);
                job.PrepareProblem = ex.Message;
            }
            finally { job.IdSettled.TrySetResult(); }
        }

        /// <summary>Makes every change a publish makes to the mod's folder, once, by whichever queue reaches the mod first. False when it cannot go out.</summary>
        private bool PrepareJob(BatchJob job)
        {
            job.Attempted = true;
            if (job.Prepared) return true;
            if (job.PrepareProblem != null) return false;
            job.PrepareProblem = PrepareJobFolder(job);
            job.Prepared = job.PrepareProblem == null;
            return job.Prepared;
        }

        private string PrepareJobFolder(BatchJob job)
        {
            PublishPlan plan = job.Plan;
            ModInfo mod = plan.Mod;
            ModPublishMetadata metadata = plan.Metadata;
            PublishDialogViewModel editor = plan.Editor;
            job.ContentFolder = mod.ContentRoot ?? mod.Folder;
            job.VersionBefore = editor.OriginalVersion;
            job.VersionWritten = null;
            job.ChangelogBefore = null;
            job.PrepareNote = null;

            if (!plan.Committed)
            {
                string commitProblem = editor.Commit();
                if (commitProblem != null) return commitProblem;
                plan.Committed = true;
            }
            else
            {
                try { ModPublishMetadataEditor.WriteVersion(mod.ModJsonPath, metadata.Version); }
                catch (Exception ex)
                {
                    Logger.LogException("Write mod.json version of " + mod.DisplayName, ex);
                    return T("PublishFailed", ("Problem", ex.Message));
                }
            }
            job.VersionWritten = metadata.Version;
            string Fail(string problem)
            {
                RollBackVersion(mod, job.VersionBefore, job.VersionWritten);
                return problem;
            }
            try
            {
                RememberBumpPolicy(mod, plan.BumpKey, editor.BumpPolicy);
                try
                {
                    LauncherMetaWriter.StampAuthor(mod.Folder, settings.AuthorName, true);
                    LauncherMetaWriter.StampUid(mod.Folder);
                }
                catch (Exception ex)
                {
                    Logger.LogException("Stamp author and uid in " + mod.Folder, ex);
                    return Fail(T("AuthorStampFailed", ("Problem", ex.Message)));
                }
                // A dependency published earlier in this batch has its Workshop id now: write it into this mod's list.
                List<string> notes = DependencyIds.Resolve(AllMods.ToList(), new[] { mod })
                    .Select(p => T("DependencyIdsNotWritten", ("Mod", p.Mod), ("Problem", p.Problem))).ToList();

                job.Description = null;
                // Steam's text becomes the local file (so the upload has it) and the page is left as it is.
                if (job.WantsSteam && plan.UseSteamDescription)
                    ModDescriptionFile.Save(job.ContentFolder, editor.DescriptionFileName, editor.SteamDescriptionText);
                else if (job.WantsSteam && editor.ReplaceDescription)
                {
                    job.Description = ModPublishMetadataEditor.ResolveSteamDescription(job.ContentFolder, metadata);
                    if (job.Description != null && SteamDescriptionLimit.Over(job.Description) > 0)
                        return Fail(PublishDialogViewModel.DescriptionTooLongText(L, job.Description, editor.DescriptionFileName));
                }
                string signProblem = SignForPublish(mod, job.ContentFolder, metadata.Version);
                if (signProblem != null) return Fail(signProblem);

                // The changelog is stamped before the uploads, not after, so both send the same file. A Republish leaves it alone.
                if (!plan.IsRepublish)
                {
                    try
                    {
                        string changelog = Path.Combine(job.ContentFolder, ModChangelog.FileName);
                        byte[] before = File.Exists(changelog) ? File.ReadAllBytes(changelog) : null;
                        if (ModChangelog.Stamp(job.ContentFolder, metadata.Version, DateTime.Now)) job.ChangelogBefore = before;
                    }
                    catch (Exception ex)
                    {
                        Logger.LogException("Stamp changelog of " + mod.DisplayName, ex);
                        notes.Add(T("PublishChangelogStampFailed", ("Problem", ex.Message)));
                    }
                }
                if (notes.Count > 0) job.PrepareNote = string.Join("\n", notes);
                return null;
            }
            catch (Exception ex)
            {
                Logger.LogException("Prepare " + mod.DisplayName + " for publishing", ex);
                return Fail(T("PublishFailed", ("Problem", ex.Message)));
            }
        }

        private async Task UploadBatchJobAsync(BatchJob job, SemaphoreSlim queue, IBatchGridHandle grid, CancellationToken cancel)
        {
            await queue.WaitAsync();
            try
            {
                await LetUiPaintAsync();
                if (cancel.IsCancellationRequested) return;
                if (!PrepareJob(job)) { grid.Set(job.Row, BatchColumn.Steam, StepState.Failed); return; }
                PublishPlan plan = job.Plan;
                ModInfo mod = plan.Mod;
                PublishDialogViewModel editor = plan.Editor;
                SetStatus(T("BatchPublishRunning", ("Mod", mod.DisplayName ?? mod.Id ?? mod.Folder), ("Index", job.Number), ("Total", job.Total)));
                grid.Set(job.Row, BatchColumn.Steam, StepState.Running);
                SteamLinkPlan linkPlan = SteamLinks.Plan(mod, AllMods.ToList(), settings.LinkOptionalModsOnSteam);
                ModPublishRequest request = new ModPublishRequest
                {
                    DependencyIds = linkPlan.Wanted,
                    TrimDependencies = settings.TrimSteamLinks,
                    ContentFolder = job.ContentFolder,
                    Title = plan.Metadata.DisplayName,
                    // Null leaves the Steam page's description untouched.
                    Description = job.Description,
                    PreviewImagePath = string.IsNullOrWhiteSpace(plan.Metadata.PreviewImage) ? null : Path.Combine(job.ContentFolder, plan.Metadata.PreviewImage),
                    ExistingWorkshopId = long.TryParse(mod.WorkshopId, out long existingId) ? existingId : (long?)null,
                    Visibility = editor.SelectedVisibility,
                    ChangeNote = ModChangelog.ChangeNote(job.ContentFolder, plan.Metadata.Version),
                    Cancel = cancel
                };
                IModPublisher publisher = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
                bool needsAgreement = false;
                ModPublishResult result = null;
                if (job.NewItem)
                {
                    request.CreateOnly = true;
                    result = await SendToSteamAsync(publisher, request, job, queue, grid, cancel);
                    // An id means the item exists, whatever else happened: keep it so nothing creates a second one.
                    if (result?.WorkshopId != null) KeepCreatedItem(job, result.WorkshopId.Value);
                    if (result == null || !result.WorkshopId.HasValue || !string.IsNullOrEmpty(result.ErrorMessage) || cancel.IsCancellationRequested)
                    {
                        FailSteam(job, result, grid, cancel);
                        return;
                    }
                    needsAgreement = result.NeedsWorkshopAgreement;
                    // The id is now in mod.json: sign over it before either upload reads the folder.
                    string signProblem = SignForPublish(mod, job.ContentFolder, plan.Metadata.Version);
                    if (signProblem != null)
                    {
                        job.SteamProblem = signProblem;
                        grid.Set(job.Row, BatchColumn.Steam, StepState.Failed);
                        return;
                    }
                    job.IdSettled.TrySetResult();
                    request.CreateOnly = false;
                    request.ExistingWorkshopId = result.WorkshopId;
                }
                result = await SendToSteamAsync(publisher, request, job, queue, grid, cancel);
                if (result == null || cancel.IsCancellationRequested || !result.WorkshopId.HasValue || !string.IsNullOrEmpty(result.ErrorMessage))
                {
                    FailSteam(job, result, grid, cancel);
                    return;
                }
                result.NeedsWorkshopAgreement |= needsAgreement;
                job.SteamDone = true;
                grid.Set(job.Row, BatchColumn.Steam, StepState.Done);
                string id = result.WorkshopId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                List<string> notes = new List<string>();
                try { PublishedState.Record(id, job.ContentFolder, sentDescription: plan.UseSteamDescription ? editor.SteamDescriptionText : job.Description, version: plan.Metadata.Version); }
                catch (Exception ex)
                {
                    Logger.LogException("Record published state of " + mod.DisplayName, ex);
                    notes.Add(T("PublishStateRecordFailed", ("Problem", ex.Message)));
                }
                if (result.NeedsWorkshopAgreement) notes.Add(T("PublishNeedsWorkshopAgreement"));
                job.LinkText = SteamLinkReport(result, linkPlan, AllMods.ToList());
                job.LinkTrouble = result.LinkProblems.Count > 0 || linkPlan.Unlinkable.Count > 0;
                // Steam can quietly hold an item private (e.g. until the Workshop agreement is accepted), so check it took the setting.
                ModVisibility? requested = editor.SelectedVisibility;
                ModVisibility? actual = requested.HasValue ? await ReadVisibilityAsync(result.WorkshopId.Value) : null;
                bool differs = requested.HasValue && actual.HasValue && actual != requested;
                if (differs) notes.Add(T("PublishVisibilityDiffers", ("Requested", T(PublishDialogViewModel.LabelKey(requested.Value))), ("Actual", T(PublishDialogViewModel.LabelKey(actual.Value)))));
                job.SteamNote = notes.Count > 0 ? string.Join("\n", notes) : null;
            }
            catch (Exception ex)
            {
                Logger.LogException("Publish Mod to Workshop", ex);
                if (job.SteamDone) job.SteamNote = T("PublishFailed", ("Problem", ex.Message));
                else
                {
                    job.SteamProblem = T("PublishFailed", ("Problem", ex.Message));
                    grid.Set(job.Row, BatchColumn.Steam, StepState.Failed);
                }
            }
            finally
            {
                job.IdSettled.TrySetResult();
                queue.Release();
            }
        }

        /// <summary>
        /// One Steam request, tried again after a wait while Steam says it is being asked too often. The queue is given up for the wait, so
        /// updates of existing items are not held by a limit on new ones. Null when the run was cancelled during a wait.
        /// </summary>
        private async Task<ModPublishResult> SendToSteamAsync(IModPublisher publisher, ModPublishRequest request, BatchJob job, SemaphoreSlim queue, IBatchGridHandle grid, CancellationToken cancel)
        {
            ModInfo mod = job.Plan.Mod;
            ModPublishResult result = await Task.Run(() => publisher.Publish(request));
            foreach (int seconds in RateLimitWaitSeconds)
            {
                if (!result.RateLimited || cancel.IsCancellationRequested) break;
                Logger.Log("Workshop publish rate limited", mod.DisplayName + ": trying again in " + seconds + " seconds.");
                grid.Set(job.Row, BatchColumn.Steam, StepState.Waiting);
                queue.Release();
                // Said in the grid itself, counting down: the hourglass alone does not tell why nothing is happening.
                string waiting = job.NewItem && job.GitHubPending ? "BatchRateLimitedNewItem" : "BatchRateLimited";
                try
                {
                    for (int left = seconds; left > 0; left--)
                    {
                        grid.SetNotice(job.Row, T(waiting, ("Mod", mod.DisplayName ?? mod.Id ?? mod.Folder), ("Seconds", left)));
                        await Task.Delay(TimeSpan.FromSeconds(1), cancel);
                    }
                }
                catch (OperationCanceledException) { } // Cancel ends the wait; the check below reports it
                finally
                {
                    grid.SetNotice(job.Row, null);
                    await queue.WaitAsync();
                }
                if (cancel.IsCancellationRequested) return null;
                grid.Set(job.Row, BatchColumn.Steam, StepState.Running);
                result = await Task.Run(() => publisher.Publish(request));
            }
            return result;
        }

        /// <summary>Writes a new item's id into the mod, and into the list, where the mods that depend on it look for it.</summary>
        private void KeepCreatedItem(BatchJob job, long workshopId)
        {
            ModInfo mod = job.Plan.Mod;
            RememberCreatedItem(job.Plan, workshopId);
            foreach (ModInfo same in AllMods.Where(m => !m.IsWorkshop && string.Equals(m.Folder, mod.Folder, StringComparison.OrdinalIgnoreCase)))
                same.WorkshopId = mod.WorkshopId;
            job.NewItem = false;
        }

        private void FailSteam(BatchJob job, ModPublishResult result, IBatchGridHandle grid, CancellationToken cancel)
        {
            job.SteamProblem = cancel.IsCancellationRequested ? T("PublishCancelledStatus") : T("PublishFailed", ("Problem", result?.ErrorMessage ?? ""));
            grid.Set(job.Row, BatchColumn.Steam, StepState.Failed);
        }

        private async Task ReleaseBatchJobAsync(BatchJob job, SemaphoreSlim queue, IBatchGridHandle grid, CancellationToken cancel)
        {
            // A mod new to Steam has no Workshop id to put in the release until its item is created; without one there is no release.
            if (job.NewItem && job.SteamPending)
            {
                await job.IdSettled.Task;
                if (job.NewItem) return;
            }
            await queue.WaitAsync();
            try
            {
                await LetUiPaintAsync();
                if (cancel.IsCancellationRequested) return;
                if (!PrepareJob(job)) { grid.Set(job.Row, BatchColumn.GitHub, StepState.Failed); return; }
                ModInfo mod = job.Plan.Mod;
                ReleaseReport report = await ReleaseToGitHubAsync(mod, job.Plan.Metadata, job.ContentFolder, mod.WorkshopId, job.SteamDone, state => grid.Set(job.Row, BatchColumn.GitHub, state), job.Plan.IsRepublish || job.Plan.ReplaceApproved);
                job.GitHubText = report.Text;
                if (report.Released)
                {
                    job.GitHubDone = true;
                    job.GitHubNote = report.NeedsAttention ? report.Text : null;
                }
                else if (!report.Failed && job.WantsSteam)
                {
                    job.GitHubDeclined = true;
                    job.GitHubNote = report.Text;
                }
                else job.GitHubProblem = report.Text;
            }
            catch (Exception ex)
            {
                Logger.LogException("GitHub release of " + job.Plan.Mod.DisplayName + " in a batch", ex);
                job.GitHubProblem = T("ReleaseFailed", ("Problem", ex.Message));
                grid.Set(job.Row, BatchColumn.GitHub, StepState.Failed);
            }
            finally { queue.Release(); }
        }

        /// <summary>After both queues are done with a mod: keep what was written if anything went out, else put the folder back.</summary>
        private void FinishBatchJob(BatchJob job)
        {
            if (!job.Prepared) return;
            PublishPlan plan = job.Plan;
            if (job.Sent)
            {
                // A Republish went out as the old version; the folder goes back to the version being worked on.
                if (plan.IsRepublish) RollBackVersion(plan.Mod, job.VersionBefore, job.VersionWritten);
                MarkPublishedAsPlayed(plan.Mod);
                return;
            }
            RollBackVersion(plan.Mod, job.VersionBefore, job.VersionWritten);
            if (job.ChangelogBefore != null)
            {
                try { File.WriteAllBytes(Path.Combine(job.ContentFolder, ModChangelog.FileName), job.ChangelogBefore); }
                catch (Exception ex)
                {
                    Logger.LogException("Restore changelog of " + plan.Mod.DisplayName, ex);
                    job.PrepareProblem = T("PublishChangelogStampFailed", ("Problem", ex.Message));
                }
            }
            // A retry starts over from an untouched folder.
            job.Prepared = false;
        }

        /// <summary>A retry of a Republish with one channel already sent: mod.json goes back to the sent version while the other is sent.</summary>
        private static void RestoreRepublishVersion(BatchJob job)
        {
            if (job.Prepared && job.Plan.IsRepublish) ModPublishMetadataEditor.WriteVersion(job.Plan.Mod.ModJsonPath, job.VersionWritten);
        }
    }
}
