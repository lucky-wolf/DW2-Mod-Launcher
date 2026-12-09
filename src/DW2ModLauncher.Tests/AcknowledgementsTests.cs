extern alias loader;
using System.Collections.Generic;
using loader::DW2ModLauncher.Loader;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class AcknowledgementsTests
    {
        static ModStatusSnapshot Mod(params string[] errors) => new ModStatusSnapshot
        {
            Id = "A",
            Name = "A",
            Level = errors.Length > 0 ? StatusLevel.Error : StatusLevel.Ok,
            Errors = new List<string>(errors)
        };

        static List<ModStatusSnapshot> One(ModStatusSnapshot m) => new List<ModStatusSnapshot> { m };

        [Fact]
        public void CopiedProblemsStopShowingAsProblems()
        {
            var a = new Acknowledgements();
            a.Acknowledge(Mod("boom"));
            ModStatusSnapshot shown = a.Apply(One(Mod("boom")))[0];
            Assert.Equal(StatusLevel.Ok, shown.Level);
            Assert.True(shown.Acknowledged);
        }

        [Fact]
        public void ANewErrorBringsTheColourBack()
        {
            var a = new Acknowledgements();
            a.Acknowledge(Mod("boom"));
            ModStatusSnapshot shown = a.Apply(One(Mod("boom", "again")))[0];
            Assert.Equal(StatusLevel.Error, shown.Level);
            Assert.False(shown.Acknowledged);
        }

        [Fact]
        public void AWarningIsAcknowledgedToo()
        {
            var warn = Mod();
            warn.Level = StatusLevel.Warn;
            warn.Details.Add(new StatusDetail { Key = "k", Text = "t", Level = StatusLevel.Warn });
            var a = new Acknowledgements();
            a.Acknowledge(warn);
            Assert.Equal(StatusLevel.Ok, a.Apply(One(warn))[0].Level);
        }

        [Fact]
        public void OtherModsAreNotAffected()
        {
            var a = new Acknowledgements();
            a.Acknowledge(Mod("boom"));
            ModStatusSnapshot other = Mod("boom");
            other.Id = "B";
            Assert.Equal(StatusLevel.Error, a.Apply(One(other))[0].Level);
        }

        [Fact]
        public void AMarkedModIsNotWorstAndTheLineStaysQuiet()
        {
            var a = new Acknowledgements();
            a.Acknowledge(Mod("boom"));
            List<ModStatusSnapshot> shown = a.Apply(One(Mod("boom")));
            Assert.Equal(StatusLevel.Ok, StatusText.Worst(shown));
        }
    }
}
