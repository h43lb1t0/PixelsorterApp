using PixelsorterApp.Models.Presets;
using PixelsorterClassLib.Core;


namespace PixelsorterApp.Services
{
    internal class RandomSettingsService : IRandomSettingsService
    {
        private const int ArbitraryAngleWeight = 2;
        private const bool DefaultUseModel = false;
        private const string DefaultSortByPenalty = "Lightness=0.55";

        private static readonly (bool Subject, bool Canny, bool Luminance)[] AllowedMaskCombinations =
        [
            (false, false, false),
            (true,  false, false),
            (false, true,  false),
            (false, false, true),
            (true,  true,  false),
            (true,  false, true),
            (false, true,  true)
        ];


        public PresetState GenerateRandomPresetState()
        {
            throw new NotImplementedException();
        }

        public List<PresetState> GenerateRandomPresetStates(int count = 2000)
        {
            List<PresetState> presetStates = [];
            for (int i = 0; i < count; i++)
            {
                presetStates.Add(GenerateRandomPresetState());
            }
            return presetStates;
        }
    }
}
