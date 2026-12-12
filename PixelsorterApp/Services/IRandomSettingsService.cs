using PixelsorterApp.Models.Presets;
using System;
using System.Collections.Generic;
using System.Text;

namespace PixelsorterApp.Services
{
    internal interface IRandomSettingsService
    {
        public PresetState GenerateRandomPresetState();

        public List<PresetState> GenerateRandomPresetStates(int count);
    }
}
