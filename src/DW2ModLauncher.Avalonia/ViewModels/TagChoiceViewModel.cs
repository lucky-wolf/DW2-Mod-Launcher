using System;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    /// <summary>One tick box of the mod list's tag filter.</summary>
    public sealed class TagChoiceViewModel : ViewModelBase
    {
        private readonly Action<TagChoiceViewModel> changed;
        private bool isChecked;

        public TagChoiceViewModel(string tag, int count, bool isChecked, Action<TagChoiceViewModel> changed)
        {
            Tag = tag;
            Count = count;
            this.isChecked = isChecked;
            this.changed = changed;
        }

        public string Tag { get; }
        /// <summary>How many installed mods have the tag.</summary>
        public int Count { get; }
        public string Label { get { return Tag + " (" + Count + ")"; } }
        public bool IsChecked { get { return isChecked; } set { if (Set(ref isChecked, value)) changed(this); } }
    }
}
