namespace DW2ModLauncher.Core.Models
{
    /// <summary>The 3D engine choice for a launch. Numbers are saved in the settings file, so never reorder or reuse them.</summary>
    public enum GameGraphics
    {
        /// <summary>No switch: the game's own setting decides.</summary>
        Auto = 0,
        /// <summary>--use-dx11: the native Direct3D 11.</summary>
        DirectX11 = 1,
        /// <summary>--use-dxvk2: Vulkan through DXVK 2.x.</summary>
        Vulkan2 = 2,
        /// <summary>--use-dxvk: Vulkan through DXVK 1.x.</summary>
        Vulkan1 = 3,
    }
}
