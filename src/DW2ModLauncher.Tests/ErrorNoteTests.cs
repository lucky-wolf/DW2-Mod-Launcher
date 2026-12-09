extern alias loader;
using System.Collections.Generic;
using loader::DW2ModLauncher.Loader;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class ErrorNoteTests
    {
        static List<ModStatusSnapshot> Mods(params (string Id, string[] Errors)[] mods)
        {
            var list = new List<ModStatusSnapshot>();
            foreach (var m in mods) list.Add(new ModStatusSnapshot { Id = m.Id, Name = m.Id, Level = m.Errors.Length > 0 ? StatusLevel.Error : StatusLevel.Ok, Errors = new List<string>(m.Errors) });
            return list;
        }

        [Fact]
        public void NoErrorsNoNote()
        {
            var t = new ErrorNoteTracker();
            t.Observe(Mods(("A", new string[0])), 0);
            Assert.Equal(0f, t.Alpha(0));
            Assert.Empty(t.Mods);
        }

        [Fact]
        public void NewErrorShowsHoldsThenFades()
        {
            var t = new ErrorNoteTracker();
            t.Observe(Mods(("A", new[] { "boom" })), 1000);
            Assert.Equal(1f, t.Alpha(1000));
            Assert.Equal(1f, t.Alpha(1000 + ErrorNoteTracker.HoldMs));
            Assert.InRange(t.Alpha(1000 + ErrorNoteTracker.HoldMs + ErrorNoteTracker.FadeMs / 2), 0.4f, 0.6f);
            Assert.Equal(0f, t.Alpha(1000 + ErrorNoteTracker.HoldMs + ErrorNoteTracker.FadeMs));
            Assert.Equal("A", Assert.Single(t.Mods).Key);
        }

        [Fact]
        public void SameErrorAgainIsNotNew()
        {
            var t = new ErrorNoteTracker();
            t.Observe(Mods(("A", new[] { "boom" })), 0);
            t.Observe(Mods(("A", new[] { "boom" })), 100000);
            Assert.Equal(0f, t.Alpha(100000));
        }

        [Fact]
        public void MoreErrorsWhileUpAddToTheNoteAndHoldItAgain()
        {
            var t = new ErrorNoteTracker();
            t.Observe(Mods(("A", new[] { "one" })), 0);
            t.Observe(Mods(("A", new[] { "one", "two" }), ("B", new[] { "x" })), 3000);
            var mods = t.Mods;
            Assert.Equal(2, mods.Count);
            Assert.Equal("A", mods[0].Key);
            Assert.Equal(2, mods[0].Value);
            Assert.Equal("B", mods[1].Key);
            Assert.Equal(1, mods[1].Value);
            Assert.Equal(1f, t.Alpha(3000 + ErrorNoteTracker.HoldMs));
        }

        [Fact]
        public void ANewErrorAfterTheFadeStartsAFreshNote()
        {
            var t = new ErrorNoteTracker();
            t.Observe(Mods(("A", new[] { "one" })), 0);
            t.Observe(Mods(("A", new[] { "one" }), ("B", new[] { "x" })), 60000);
            Assert.Equal("B", Assert.Single(t.Mods).Key);
        }

        [Fact]
        public void LoadFailureCounts()
        {
            var t = new ErrorNoteTracker();
            t.Observe(new List<ModStatusSnapshot> { new ModStatusSnapshot { Id = "A", Name = "A", LoadError = "DLL not found", Level = StatusLevel.Error } }, 0);
            Assert.Equal(1f, t.Alpha(0));
        }
    }
}
