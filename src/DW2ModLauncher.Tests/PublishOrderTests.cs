using System.Collections.Generic;
using System.Linq;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Publishing;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class PublishOrderTests
    {
        private static ModInfo Mod(string id, params string[] deps)
        {
            return new ModInfo { Id = id, DisplayName = id, Folder = "mods/" + id, Dependencies = deps.Select(d => new LauncherDependency { mod = d }).ToList() };
        }

        private static string Names(List<ModInfo> batch, List<PublishStep> order)
        {
            return string.Join(" ", order.Select(s => batch[s.Index].Id));
        }

        [Fact]
        public void DependenciesGoFirst_TheRestKeepTheirOrder()
        {
            List<ModInfo> batch = new List<ModInfo> { Mod("App", "Lib"), Mod("Other"), Mod("Lib", "Base"), Mod("Base") };
            List<PublishStep> order = PublishOrder.Sort(batch, batch);

            Assert.Equal("Base Lib App Other", Names(batch, order));
            Assert.Equal(new[] { 2 }, order.Single(s => s.Index == 0).After);
        }

        [Fact]
        public void ADependencyOutsideTheBatchIsIgnored()
        {
            List<ModInfo> batch = new List<ModInfo> { Mod("App", "Elsewhere") };
            List<ModInfo> all = new List<ModInfo> { batch[0], Mod("Elsewhere") };

            Assert.Empty(PublishOrder.Sort(batch, all).Single().After);
        }

        [Fact]
        public void ACircleIsPublishedOnceEach_WithoutWaitingForALaterMod()
        {
            List<ModInfo> batch = new List<ModInfo> { Mod("A", "B"), Mod("B", "A") };
            List<PublishStep> order = PublishOrder.Sort(batch, batch);

            Assert.Equal("B A", Names(batch, order));
            Assert.Empty(order[0].After);
            Assert.Equal(new[] { 1 }, order[1].After);
        }
    }
}
