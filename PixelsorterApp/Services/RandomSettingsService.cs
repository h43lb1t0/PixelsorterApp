using PixelsorterApp.Models.Presets;
using PixelsorterClassLib.Core;

namespace PixelsorterApp.Services
{
    public class RandomSettingsService(IImageProcessingService imageProcessingService) : IRandomSettingsService
    {
        private readonly IImageProcessingService imageProcessingService = imageProcessingService;

        private const int ArbitraryAngleWeight = 2;

        // All valid mask subsets the App allows (0, 1, or 2 masks; never all 3, never ChunkMask).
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

        private static readonly (bool Subject, bool Canny, bool Luminance)[] NoSubjectMaskCombinations =
            [.. AllowedMaskCombinations.Where(c => !c.Subject)];

        private static readonly string[] SortByNames = [.. SortBy.GetAllSortingCriteria().Keys];

        private static readonly SortDirections[] AllDirections = Enum.GetValues<SortDirections>();

        private static readonly SortDirections[] NoMaskDirections = [.. AllDirections.Where(d => !d.ToString().Contains("mask", StringComparison.OrdinalIgnoreCase))];

        private bool CanUseSubjectMask =>
            Preferences.Get("MaskingLicenseAccepted", false) && imageProcessingService.IsBackgroundMaskReady;

        public PresetState GenerateRandomPresetState()
        {
            return GenerateRandomPresetState(CanUseSubjectMask);
        }

        private static PresetState GenerateRandomPresetState(bool allowSubjectMask)
        {
            var rng = Random.Shared;

            var maskCombinations = allowSubjectMask ? AllowedMaskCombinations : NoSubjectMaskCombinations;
            var (useSubject, useCanny, useLuminance) = maskCombinations[rng.Next(maskCombinations.Length)];
            int maskCount = (useSubject ? 1 : 0) + (useCanny ? 1 : 0) + (useLuminance ? 1 : 0);

            // Matches MainPageViewModel: ShowWhatToSortSubject / ShowWhatToSortLum are only shown when a single mask is active.
            float? subjectDetectionSensitivity = useSubject
                ? MathF.Round(1f + rng.NextSingle() * (99.99f - 1f), 2)
                : null;
            int? subjectMaskPadding = useSubject
                ? rng.Next(1, 101)
                : null;
            bool? useInvertedSubjectMask = useSubject
                ? maskCount == 1 && rng.Next(2) == 1
                : null;

            // Matches CannyMaskOptionsView: slider range 1..99 (int percent).
            int? cannyThresholdPercent = useCanny
                ? rng.Next(1, 100)
                : null;

            // Matches LuminanceMaskView: slider range 1..99 (int percent).
            int? lumThresholdPercent = useLuminance
                ? rng.Next(1, 100)
                : null;
            bool? useInvertedLumMask = useLuminance
                ? maskCount == 1 && rng.Next(2) == 1
                : null;

            // Matches MaskCombinationView: only shown when 2 masks are enabled.
            bool? useSubtractMasks = maskCount == 2
                ? rng.Next(2) == 0
                : null;

            // Matches MainPageViewModel.RefreshSortDirectionOptions: IntoMask is only allowed when at least 1 mask is enabled.
            var allowedDirections = maskCount > 0 ? AllDirections : NoMaskDirections;
            var direction = PickDirection(rng, allowedDirections);

            // Matches MainPage.xaml angle slider: 0..360 rounded to 2 decimal places.
            float? arbitraryAngle = direction == SortDirections.ArbitraryAngle
                ? MathF.Round(rng.NextSingle() * 360f, 2)
                : null;

            var sortByName = SortByNames[rng.Next(SortByNames.Length)];

            return new PresetState
            {
                UseSubjectMask = useSubject,
                UseCanny = useCanny,
                UseLumMask = useLuminance,
                SubjectDetectionSensitivity = subjectDetectionSensitivity,
                SubjectMaskPadding = subjectMaskPadding,
                UseInvertedSubjectMask = useInvertedSubjectMask,
                CannyThresholdPercent = cannyThresholdPercent,
                LumThresholdPercent = lumThresholdPercent,
                UseInvertedLumMask = useInvertedLumMask,
                UseSubtractMasks = useSubtractMasks,
                DirectionName = direction.ToString(),
                ArbitraryAngle = arbitraryAngle,
                SortByName = sortByName
            };
        }

        public List<PresetState> GenerateRandomPresetStates(int count = 2000)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);

            bool allowSubjectMask = CanUseSubjectMask;
            List<PresetState> presetStates = [with(count)];
            for (int i = 0; i < count; i++)
            {
                presetStates.Add(GenerateRandomPresetState(allowSubjectMask));
            }
            return presetStates;
        }

        private static SortDirections PickDirection(Random rng, SortDirections[] allowedDirections)
        {
            int totalWeight = 0;
            foreach (var dir in allowedDirections)
            {
                totalWeight += dir == SortDirections.ArbitraryAngle ? ArbitraryAngleWeight : 1;
            }

            int roll = rng.Next(totalWeight);
            foreach (var dir in allowedDirections)
            {
                int weight = dir == SortDirections.ArbitraryAngle ? ArbitraryAngleWeight : 1;
                if (roll < weight)
                {
                    return dir;
                }
                roll -= weight;
            }

            return allowedDirections[^1];
        }
    }
}
