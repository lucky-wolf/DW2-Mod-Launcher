using System.Linq;
using DW2ModLauncher.XmlPatching;
using Xunit;

namespace DW2ModLauncher.Tests.XmlPatching
{
    /// <summary>What a patch naming an entity that no data defines counts as: the mod's patchMissing, a file's or an entity's onMissing.</summary>
    public class PatchMissingTests
    {
        private const string Body = "<Race id=\"99\"><Aggression>2</Aggression></Race>";

        private static PatchTestKit Run(string root, string mod, string body = Body, string data = "<Race><RaceId>0</RaceId></Race>")
        {
            PatchTestKit kit = new PatchTestKit();
            kit.Runner.AddFile("mod", "patches/p.xml", "<" + root + ">" + body + "</ArrayOfRace>", onMissing: mod);
            kit.Apply(kit.Races(data));
            kit.Runner.Finish();
            return kit;
        }

        private static int Count(PatchTestKit kit, Severity severity)
        {
            return kit.Report.Entries.Count(e => e.Severity == severity && e.Message.Contains("is not defined by any loaded"));
        }

        [Fact]
        public void Without_A_Setting_A_Missing_Entity_Is_An_Error_That_Counts_As_Skipped()
        {
            PatchTestKit kit = Run("ArrayOfRace", null);
            Assert.Equal(1, Count(kit, Severity.Error));
            Assert.Equal(1, kit.Report.Skipped("patches/p.xml"));
        }

        [Fact]
        public void The_Mod_Setting_Info_Logs_Info_And_Skips_Nothing()
        {
            PatchTestKit kit = Run("ArrayOfRace", "info");
            Assert.Equal(0, Count(kit, Severity.Error));
            Assert.Equal(1, Count(kit, Severity.Info));
            Assert.Equal(0, kit.Report.Skipped("patches/p.xml"));
        }

        [Fact]
        public void The_Mod_Setting_Warning_Logs_A_Warning_And_Skips_Nothing()
        {
            PatchTestKit kit = Run("ArrayOfRace", "warning");
            Assert.Equal(1, Count(kit, Severity.Warning));
            Assert.Equal(0, Count(kit, Severity.Error));
            Assert.Equal(0, kit.Report.Skipped("patches/p.xml"));
        }

        [Fact]
        public void The_File_Overrides_The_Mod_And_The_Entity_Overrides_The_File()
        {
            // the file says info over the mod's error
            Assert.Equal(1, Count(Run("ArrayOfRace onMissing=\"info\"", null), Severity.Info));
            // the entity says error over the file's info
            PatchTestKit kit = Run("ArrayOfRace onMissing=\"info\"", "info", "<Race id=\"99\" onMissing=\"error\"><Aggression>2</Aggression></Race>");
            Assert.Equal(1, Count(kit, Severity.Error));
            Assert.Equal(1, kit.Report.Skipped("patches/p.xml"));
        }

        [Fact]
        public void A_Bad_Mod_Value_Is_Reported_And_Does_Not_Hide_Anything()
        {
            PatchTestKit kit = Run("ArrayOfRace", "whatever");
            Assert.Contains(kit.Errors(), m => m.Contains("patchMissing=\"whatever\"") && m.Contains("use error, warning or info"));
            Assert.Equal(1, Count(kit, Severity.Error));
        }

        [Fact]
        public void A_Bad_Entity_Or_File_Value_Is_An_Error()
        {
            PatchTestKit entity = Run("ArrayOfRace", null, "<Race id=\"99\" onMissing=\"sometimes\"><Aggression>2</Aggression></Race>");
            Assert.Contains(entity.Errors(), m => m.Contains("onMissing=\"sometimes\" is not valid"));
            PatchTestKit file = Run("ArrayOfRace onMissing=\"sometimes\"", null);
            Assert.Contains(file.Errors(), m => m.Contains("onMissing=\"sometimes\" is not valid"));
        }

        [Fact]
        public void A_List_Item_The_Data_Lacks_Follows_The_Same_Setting_But_A_Wrong_Index_Is_Always_An_Error()
        {
            string gone = "<Race id=\"0\"><Bonuses><Bonus id=\"PlagueCuring\"><Amount>1</Amount></Bonus></Bonuses></Race>";
            string wrong = "<Race id=\"0\"><Bonuses><Bonus index=\"9\"><Amount>1</Amount></Bonus></Bonuses></Race>";

            PatchTestKit byDefault = Run("ArrayOfRace", null, gone, PatchTestKit.HumanRace);
            Assert.Contains(byDefault.Errors(), m => m.Contains("no such item"));
            Assert.Equal(1, byDefault.Report.Skipped("patches/p.xml"));

            PatchTestKit info = Run("ArrayOfRace", "info", gone, PatchTestKit.HumanRace);
            Assert.Empty(info.Errors());
            Assert.Contains(info.Report.Entries, e => e.Severity == Severity.Info && e.Message.Contains("no such item"));
            Assert.Equal(0, info.Report.Skipped("patches/p.xml"));

            PatchTestKit index = Run("ArrayOfRace", "info", wrong, PatchTestKit.HumanRace);
            Assert.Contains(index.Errors(), m => m.Contains("list has 2 item(s)"));
        }

        [Fact]
        public void OnMissing_Is_Only_For_Entities_Not_For_Nested_Elements()
        {
            PatchTestKit kit = Run("ArrayOfRace", null, "<Race id=\"0\"><Aggression onMissing=\"info\">2</Aggression></Race>");
            Assert.Contains(kit.Errors(), m => m.Contains("unknown attribute 'onMissing'"));
        }
    }
}
