using System;
using System.Collections.Generic;
using System.Linq;
using DW2ModLauncher.Core.Models;

namespace DW2ModLauncher.Core.Services.Publishing
{
    /// <summary>One mod's place in a batch: <see cref="Index"/> into the batch, and the batch mods it depends on that come before it.</summary>
    public class PublishStep
    {
        public int Index;
        public List<int> After = new List<int>();
    }

    /// <summary>
    /// The order a batch is published in: a mod comes after every batch mod it depends on, so a dependency new to Steam has its Workshop id
    /// before the mods that link to it are sent. Otherwise the picked order is kept. Mods that depend on each other in a circle cannot all
    /// come first: the one reached first goes after the rest of the circle.
    /// </summary>
    public static class PublishOrder
    {
        public static List<PublishStep> Sort(IReadOnlyList<ModInfo> batch, IList<ModInfo> all)
        {
            List<PublishStep> order = new List<PublishStep>();
            HashSet<int> visited = new HashSet<int>();
            HashSet<int> placed = new HashSet<int>();

            void Visit(int index)
            {
                if (!visited.Add(index)) return;
                PublishStep step = new PublishStep { Index = index };
                foreach (LauncherDependency dep in batch[index].Dependencies ?? new List<LauncherDependency>())
                {
                    ModInfo target = dep == null ? null : ModDependencies.Find(all, dep);
                    if (target == null) continue;
                    int other = IndexOf(batch, target);
                    if (other < 0 || other == index) continue;
                    Visit(other);
                    if (placed.Contains(other) && !step.After.Contains(other)) step.After.Add(other);
                }
                placed.Add(index);
                order.Add(step);
            }

            for (int i = 0; i < batch.Count; i++) Visit(i);
            return order;
        }

        private static int IndexOf(IReadOnlyList<ModInfo> batch, ModInfo mod)
        {
            for (int i = 0; i < batch.Count; i++)
                if (batch[i] == mod || (!mod.IsWorkshop && string.Equals(batch[i].Folder, mod.Folder, StringComparison.OrdinalIgnoreCase))) return i;
            return -1;
        }
    }
}
