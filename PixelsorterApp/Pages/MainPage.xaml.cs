using CommunityToolkit.Maui.Core.Extensions;
using CommunityToolkit.Maui.Extensions;
using Microsoft.Maui.Controls.Foldable;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Foldable;
using PixelsorterApp.Extensions;
using PixelsorterApp.Models;
using PixelsorterApp.Popups;
using PixelsorterApp.Services;
using PixelsorterApp.ViewModels;
using PixelsorterClassLib.Core;
using SkiaSharp;
using System.Diagnostics;
using UraniumUI.Pages;
using UXDivers.Popups.Maui.Controls;
using UXDivers.Popups.Services;
using Color = Microsoft.Maui.Graphics.Color;

namespace PixelsorterApp
{
    /// <summary>
    /// Code-behind host for the main page that bridges platform/UI interactions with <see cref="MainPageViewModel"/>.
    /// </summary>
    public partial class MainPage : UraniumContentPage
    {
        // other
        private readonly double DESKTOP_IMAGE_HEIGHT = 0.75;
        private readonly MainPageViewModel viewModel;
        private readonly IImageProcessingService imageProcessingService;
        private readonly IShareService shareService;

        private readonly int PopupAutoDismissTime = 1500;

        private CancellationTokenSource? _sortMessageCts;


        // image
        private string? imagePath;

        /// <summary>
        /// Caches the computed arrow overlay colors for each image path to avoid recalculating the average color on subsequent displays of the same image.
        /// </summary>
        private Dictionary<string, Color> ArrowOverlayColor = [];

        // image viewer
        private class ImageCaptionInfo
        {
            public bool IsOriginal { get; set; }
            public string? SortByKey { get; set; }
            public string? DirectionKey { get; set; }

            public string GetLocalizedText()
            {
                if (IsOriginal)
                    return PixelsorterApp.Resources.Languages.AppStrings.OriginalImage;

                var sortByDisplay = SortByKey != null
                    ? SortStringLocalizer.LocalizeSortBy(SortByKey)
                    : PixelsorterApp.Resources.Languages.AppStrings.common_Unknown;
                var directionDisplay = DirectionKey != null
                    ? SortStringLocalizer.LocalizeDirection(DirectionKey)
                    : PixelsorterApp.Resources.Languages.AppStrings.common_Unknown;

                return string.Format(PixelsorterApp.Resources.Languages.AppStrings.SortCaption,
                    sortByDisplay, directionDisplay);
            }
        }

        private readonly List<ImageCaptionInfo> imageCaptions = [];
        private readonly List<string> imagePaths = [];
        private const double MIN_WIDE_LAYOUT_WIDTH = 600;
        private const double EMPTY_IMAGE_VIEWER_HEIGHT = 190;
        private const double FOLDABLE_EMPTY_IMAGE_HEIGHT_RATIO = 0.51;
        private int currentDisplayedImageIndex = -1;
        private bool suppressSubjectMaskChangeHandling;
        private bool _isSideBySideLayout;
        private bool _isReparentingImagePreview;

        /// <summary>
        /// Initializes a new instance of the <see cref="MainPage"/> class.
        /// </summary>
        /// <param name="viewModel">The view model bound to this page.</param>
        /// <param name="imageProcessingService">Service used for image processing operations.</param>
        /// <param name="shareService">Service used for sharing images.</param>
        public MainPage(MainPageViewModel viewModel, IImageProcessingService imageProcessingService, IShareService shareService, LocalizationResourceManager.Maui.ILocalizationResourceManager localizationResourceManager)
        {
            this.viewModel = viewModel;
            this.imageProcessingService = imageProcessingService;
            this.shareService = shareService;

            InitializeComponent();
            BindingContext = this.viewModel;

            loadingOverlayBorder.StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(ImageViewer.ImageCornerRadius) };
            loadingOverlayBorder.BackgroundColor = Colors.Transparent;
            loadingOverlayBorder.Stroke = Brush.Transparent;
            loadingOverlayBorder.StrokeThickness = 0;

            SizeChanged += (_, _) =>
            {
                UpdateFoldableLayout();
                ApplyImageSizeForCurrentDevice();
            };

            this.viewModel.IsSortEnabled = false;
            this.viewModel.IsSaveVisible = false;
            this.viewModel.IsSaveEnabled = false;
            UpdateFoldableLayout();
            ApplyImageSizeForCurrentDevice();

            this.viewModel.SortRequested += OnSortRequested;
            this.viewModel.SaveRequested += OnSaveRequested;
            this.viewModel.LoadImageRequested += OnLoadImageRequested;
            this.viewModel.PropertyChanged += OnViewModelPropertyChanged;
            imageViewer.DisplayedImageIndexChanged += ImageViewer_DisplayedImageIndexChanged;
            this.viewModel.ShareRequested += OnShareRequested;

            ((System.ComponentModel.INotifyPropertyChanged)localizationResourceManager).PropertyChanged += (s, e) =>
            {
                if (currentDisplayedImageIndex >= 0 && currentDisplayedImageIndex < imageCaptions.Count)
                {
                    var captionText = imageCaptions[currentDisplayedImageIndex].GetLocalizedText();
                    viewModel.CurrentCaption = captionText;
                    SemanticProperties.SetDescription(whatIsThisLabel, $"Current image caption: {captionText}");
                    SemanticProperties.SetDescription(imageViewer, $"Image preview. {captionText}");
                }
            };
        }

        /// <summary>
        /// Handles view model property changes that require page-level async UI logic.
        /// </summary>
        /// <param name="sender">The event source.</param>
        /// <param name="e">Property change event arguments.</param>
        private async void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainPageViewModel.UseSubjectMask))
            {
                HapticFeedback.Default.Perform(HapticFeedbackType.Click);
                if (viewModel.UseSubjectMask)
                {
                    await HandleSubjectMaskEnabledAsync();
                }
            }
            else if (e.PropertyName == nameof(MainPageViewModel.UseCanny))
            {
                HapticFeedback.Default.Perform(HapticFeedbackType.Click);
            }
            else if (e.PropertyName == nameof(MainPageViewModel.UseLumMask))
            {
                HapticFeedback.Default.Perform(HapticFeedbackType.Click);
            }
            else if (e.PropertyName == nameof(MainPageViewModel.IsSaveEnabled))
            {
                await AnimateShareFabAsync(viewModel.IsSaveEnabled);
            }
            else if (e.PropertyName == nameof(MainPageViewModel.ShowAngleOverlay))
            {
                if (viewModel.ShowAngleOverlay)
                {
                    viewModel.SortDirectionArrowColor = await GetColorForAngleArrowAsync();
                }
            }
            else if (e.PropertyName == nameof(MainPageViewModel.ShowAngleSlider))
            {
                ApplyImageSizeForCurrentDevice();
            }
        }

        private void OnOpenHelpClicked(object? sender, EventArgs e)
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
        }

        /// <summary>
        /// Animates the Share FAB appearing or disappearing with smooth fade and scale transitions.
        /// </summary>
        /// <param name="show">True to animate in; false to animate out.</param>
        private async Task AnimateShareFabAsync(bool show)
        {
            if (shareFab == null)
            {
                return;
            }

            shareFab.CancelAnimations();

            if (show)
            {
                if (!shareFab.IsVisible)
                {
                    shareFab.Opacity = 0;
                    shareFab.Scale = 0.75;
                    shareFab.IsVisible = true;
                }

                await Task.WhenAll(
                    shareFab.FadeToAsync(1, 250, Easing.CubicOut),
                    shareFab.ScaleToAsync(1, 250, Easing.SpringOut)
                );
            }
            else
            {
                if (!shareFab.IsVisible)
                {
                    return;
                }

                await Task.WhenAll(
                    shareFab.FadeToAsync(0, 200, Easing.CubicIn),
                    shareFab.ScaleToAsync(0.5, 200, Easing.CubicIn)
                );
                shareFab.IsVisible = false;
            }
        }

        /// <summary>
        /// Handles sort requests raised by the view model.
        /// </summary>
        private void OnSortRequested()
        {
            _ = SortAsync();
        }

        /// <summary>
        /// Handles save requests raised by the view model.
        /// </summary>
        private void OnSaveRequested()
        {
            _ = SaveAsync();
        }

        private void OnShareRequested()
        {
            _ = ShareAsync();
        }

        /// <summary>
        /// Handles image load requests raised by the view model.
        /// </summary>
        private void OnLoadImageRequested()
        {
            _ = LoadImageAsync();
        }

        /// <summary>
        /// Handles changes to the displayed image index in the image viewer, updating the current image index and
        /// related UI elements accordingly.
        /// </summary>
        /// <remarks>When the displayed image index changes, this method updates the image caption label
        /// and accessibility descriptions to reflect the new image. The save button is disabled when the first image is
        /// displayed and enabled for all other images.</remarks>
        /// <param name="sender">The source of the event, typically the image viewer control that triggered the index change.</param>
        /// <param name="index">The new index of the displayed image. Must be greater than or equal to 0 and less than the total number of
        /// available images.</param>
        private async void ImageViewer_DisplayedImageIndexChanged(object? sender, int index)
        {
            if (_isReparentingImagePreview)
            {
                return;
            }

            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
            currentDisplayedImageIndex = index;

            if (index >= 0 && index < imageCaptions.Count)
            {
                if (viewModel.ShowAngleOverlay)
                {
                    viewModel.SortDirectionArrowColor = await GetColorForAngleArrowAsync();
                }
                var captionText = imageCaptions[index].GetLocalizedText();
                viewModel.CurrentCaption = captionText;
                SemanticProperties.SetDescription(whatIsThisLabel, $"Current image caption: {captionText}");
                SemanticProperties.SetDescription(imageViewer, $"Image preview. {captionText}");
            }

            viewModel.IsSaveEnabled = index > 0 && index < imagePaths.Count;
        }

        /// <summary>
        /// Gets the file path of the currently focused image in the image collection.
        /// </summary>
        /// <remarks>If the current displayed image index is out of range, the path of the last image in
        /// the collection is returned.</remarks>
        /// <returns>The file path of the currently displayed image if the collection is not empty; otherwise, null.</returns>
        private string? GetFocusedImagePath()
        {
            if (imagePaths.Count == 0)
            {
                return null;
            }

            if (currentDisplayedImageIndex >= 0 && currentDisplayedImageIndex < imagePaths.Count)
            {
                return imagePaths[currentDisplayedImageIndex];
            }

            return imagePaths[^1];
        }


        /// <summary>
        /// Calculates the overall average color of the image represented by the provided stream.
        /// </summary>
        /// <param name="imageStream"></param>
        /// <returns>The average color of the image.</returns>
        private Color GetOverallColor(Stream imageStream)
        {
            using var originalBitmap = SKBitmap.Decode(imageStream);
            if (originalBitmap == null)
                return Colors.Transparent;

            // Crop to the center 25% of the image to get the color directly behind the arrow
            int cropWidth = Math.Max(1, originalBitmap.Width / 4);
            int cropHeight = Math.Max(1, originalBitmap.Height / 4);
            int x = (originalBitmap.Width - cropWidth) / 2;
            int y = (originalBitmap.Height - cropHeight) / 2;

            var cropRect = new SKRectI(x, y, x + cropWidth, y + cropHeight);
            using var croppedBitmap = new SKBitmap(cropWidth, cropHeight);
            bool subsetSuccess = originalBitmap.ExtractSubset(croppedBitmap, cropRect);

            if (!subsetSuccess)
                return Colors.Transparent;

            // Target specification (1x1 pixel)
            var targetInfo = new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul);

            // Resize the CROPPED image to 1x1
            var samplingOptions = new SKSamplingOptions(SKCubicResampler.CatmullRom);
            using var singlePixelBitmap = croppedBitmap.Resize(targetInfo, samplingOptions);

            if (singlePixelBitmap == null)
                return Colors.Transparent;

            // Sample the single blended pixel
            SKColor avgColor = singlePixelBitmap.GetPixel(0, 0);

            return Color.FromRgba(avgColor.Red, avgColor.Green, avgColor.Blue, avgColor.Alpha);
        }



        /// <summary>
        /// Gets the color for the angle arrow based on the currently focused image.
        /// </summary>
        /// <returns>The color for the angle arrow.</returns>
        private async Task<Color> GetColorForAngleArrowAsync()
        {
            var app = Application.Current;
            if (app == null) return Colors.Red;
            string? path = GetFocusedImagePath();
            if (path is null || !File.Exists(path))
            {
                return app.RequestedTheme == AppTheme.Dark ? (Color)app.Resources["PrimaryDark"] : (Color)app.Resources["Primary"];
            }

            if (ArrowOverlayColor.TryGetValue(path, out var cachedColor))
            {
                return cachedColor;
            }

            try
            {
                Color arrowColor = await Task.Run(() =>
                {
                    using var inputStream = File.OpenRead(path);
                    Color average = GetOverallColor(inputStream);
                    // Get the inverse and force it to be 100% vibrant (Saturation = 1.0)
                    Color inverted = average.ToInverseColor().WithSaturation(1.0f);

                    float luminance = 0.2126f * average.Red + 0.7152f * average.Green + 0.0722f * average.Blue;

                    // Use 0.35 (darker) and 0.65 (lighter) so the color stays vibrant without turning black/white
                    return luminance > 0.5f ? inverted.WithLuminosity(0.35f) : inverted.WithLuminosity(0.65f);
                });

                ArrowOverlayColor[path] = arrowColor;

                return arrowColor;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error calculating average color for angle arrow: {ex.Message}");
                return app.RequestedTheme == AppTheme.Dark ? (Color)app.Resources["PrimaryDark"] : (Color)app.Resources["Primary"];
            }
        }


        /// <summary>
        /// Constructs a formatted string that indicates the current sorting criteria and direction.
        /// </summary>
        /// <remarks>If the selected index for either the sort criteria or direction is invalid, 'Unknown'
        /// will be displayed for that part of the caption.</remarks>
        /// <returns>A string representing the sorting criteria and direction, formatted as 'Sort by: {sortByText} • Direction:
        /// {directionText}'.</returns>
        private ImageCaptionInfo BuildSortCaption()
        {
            return new ImageCaptionInfo
            {
                IsOriginal = false,
                SortByKey = viewModel.SelectedSortBy?.Key,
                DirectionKey = viewModel.SelectedSortDirection?.Key
            };
        }

        /// <summary>
        /// Subscribes to shared-image events when the page becomes visible.
        /// </summary>
        protected override void OnAppearing()
        {
            base.OnAppearing();
            SharedImageBridge.SharedImageReceived += OnSharedImageReceived;
            DualScreenInfo.Current.PropertyChanged += OnDualScreenInfoPropertyChanged;
            UpdateFoldableLayout();

            _ = InitializeAppearingAsync();
        }

        private async Task InitializeAppearingAsync()
        {
            if (SharedImageBridge.TryConsumePendingImagePath(out var pendingImagePath) && pendingImagePath is not null)
            {
                LoadImageFromPath(pendingImagePath);
            }

            if (!Preferences.Default.Get("HasSeenGallerySuggest", false))
            {
                var popup = new ConfirmationPopup(true);
                var parameters = new Dictionary<string, object?>
                {
                    { "Title", PixelsorterApp.Resources.Languages.AppStrings.WelcomeTitle },
                    { "message", PixelsorterApp.Resources.Languages.AppStrings.WelcomeMessage },
                    { "ConfirmButton", PixelsorterApp.Resources.Languages.AppStrings.WelcomeAction },
                    { "CancelButton", PixelsorterApp.Resources.Languages.AppStrings.common_Dismiss }
                };

                var response = await IPopupService.Current.PushAsync(popup, parameters);
                Preferences.Default.Set("HasSeenGallerySuggest", true);

                if (response)
                {
                    await Navigation.PushAsync(new Pages.ExampleGallery());
                }
            }
        }

        /// <summary>
        /// Unsubscribes from shared-image events when the page is no longer visible.
        /// </summary>
        protected override void OnDisappearing()
        {
            SharedImageBridge.SharedImageReceived -= OnSharedImageReceived;
            DualScreenInfo.Current.PropertyChanged -= OnDualScreenInfoPropertyChanged;
            base.OnDisappearing();
        }

        /// <summary>
        /// Handles incoming shared image notifications.
        /// </summary>
        /// <param name="sharedImagePath">Path to the shared image file.</param>
        private void OnSharedImageReceived(string sharedImagePath)
        {
            LoadImageFromPath(sharedImagePath);
        }

        /// <summary>
        /// Loads an image from the specified file path and prepares the image viewer to display it.
        /// </summary>
        /// <remarks>This method resets any existing image masks, clears previous image captions and
        /// paths, and updates the user interface to reflect the newly loaded image. It also sets the appropriate UI
        /// elements to indicate that a new image is ready for further actions such as sorting.</remarks>
        /// <param name="path">The file path of the image to load. This must be a valid path to an image file.</param>
        private Boolean LoadImageFromPath(string path)
        {
            var ext = System.IO.Path.GetExtension(path).ToLower();
            if (ext is ".dng" or ".nef" or ".cr2" or ".arw" or ".rw2" or ".orf")
            {
                return false;
            }
            this.imagePath = path;
            imageCaptions.Clear();
            imagePaths.Clear();
            imageCaptions.Add(new ImageCaptionInfo { IsOriginal = true });
            imagePaths.Add(path);
            currentDisplayedImageIndex = 0;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                imageViewer.PrepareForImage();
                ApplyImageSizeForCurrentDevice();
                imageViewer.ClearImages();
                imageViewer.ShowImage(path);

                var originalText = imageCaptions[0].GetLocalizedText();
                viewModel.CurrentCaption = originalText;
                SemanticProperties.SetDescription(whatIsThisLabel, $"Options used for the current image: {originalText}");
                SemanticProperties.SetDescription(imageViewer, "Image preview. Original image. Double tap to load another image.");

                whatIsThisLabel.IsVisible = true;
                viewModel.IsSortEnabled = true;
                viewModel.IsSaveVisible = false;
                viewModel.IsSaveEnabled = false;
                SemanticScreenReader.Announce("Image loaded. Ready to sort.");
            });
            return true;
        }

        private void OnDualScreenInfoPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(UpdateFoldableLayout);
        }

        /// <summary>
        /// Moves the image preview card to the left pane when running on an unfolded/wide foldable screen
        /// (regardless of whether the fold is vertical or horizontal), and returns it inline to the main
        /// scrollable layout on single-pane / folded screens.
        /// </summary>
        private void UpdateFoldableLayout()
        {
            var dualScreenInfo = DualScreenInfo.Current;
            bool isVerticallySpanned = dualScreenInfo.SpanMode == TwoPaneViewMode.Wide;
            bool shouldUseSideBySide = DeviceInfo.Idiom != DeviceIdiom.Desktop
                && (isVerticallySpanned || Width >= MIN_WIDE_LAYOUT_WIDTH);

            if (shouldUseSideBySide)
            {
                if (isVerticallySpanned
                    && dualScreenInfo.SpanningBounds is { Length: 2 } bounds
                    && bounds[0].Width > 0)
                {
                    leftColumn.Width = new GridLength(bounds[0].Width, GridUnitType.Absolute);
                    hingeColumn.Width = new GridLength(Math.Max(0, dualScreenInfo.HingeBounds.Width), GridUnitType.Absolute);
                    rightColumn.Width = GridLength.Star;
                }
                else
                {
                    leftColumn.Width = GridLength.Star;
                    hingeColumn.Width = new GridLength(0, GridUnitType.Absolute);
                    rightColumn.Width = GridLength.Star;
                }
            }
            else
            {
                leftColumn.Width = new GridLength(0, GridUnitType.Absolute);
                hingeColumn.Width = new GridLength(0, GridUnitType.Absolute);
                rightColumn.Width = GridLength.Star;
            }

            if (shouldUseSideBySide == _isSideBySideLayout)
            {
                return;
            }

            _isSideBySideLayout = shouldUseSideBySide;
            _isReparentingImagePreview = true;
            try
            {
                if (shouldUseSideBySide)
                {
                    inlineImageHost.Content = null;
                    inlineImageHost.IsVisible = false;
                    imagePreviewBorder.VerticalOptions = LayoutOptions.Center;
                    if (!leftPaneHost.Children.Contains(imagePreviewBorder))
                    {
                        leftPaneHost.Children.Add(imagePreviewBorder);
                    }
                    leftPaneHost.IsVisible = true;
                }
                else
                {
                    leftPaneHost.IsVisible = false;
                    leftPaneHost.Children.Remove(imagePreviewBorder);
                    imagePreviewBorder.VerticalOptions = LayoutOptions.Start;
                    inlineImageHost.Content = imagePreviewBorder;
                    inlineImageHost.IsVisible = true;
                }
            }
            finally
            {
                _isReparentingImagePreview = false;
            }

            ApplyImageSizeForCurrentDevice();
        }

        /// <summary>
        /// Adjusts the maximum height of the image viewer and its containing border to optimize image display for the
        /// current device type.
        /// </summary>
        /// <remarks>For desktop devices, the image viewer's maximum height is set relative to the current
        /// height of the containing element, providing a tailored viewing experience. For open foldable devices
        /// displaying the image viewer on the left screen, the maximum height is bounded to fit within the pane.
        /// For single-pane mobile devices, both the image viewer and its border allow unlimited height.</remarks>
        private void ApplyImageSizeForCurrentDevice()
        {
            if (DeviceInfo.Idiom == DeviceIdiom.Desktop)
            {
                imagePreviewBorder.MaximumHeightRequest = double.PositiveInfinity;
                imageViewer.MaximumHeightRequest = this.Height > 0
                    ? this.Height * DESKTOP_IMAGE_HEIGHT
                    : double.PositiveInfinity;
                return;
            }

            if (_isSideBySideLayout)
            {
                double reservedChromeHeight = viewModel.ShowAngleSlider ? 180 : 110;
                double maxViewerHeight = this.Height > 0
                    ? Math.Max(120, this.Height - reservedChromeHeight)
                    : double.PositiveInfinity;

                imagePreviewBorder.MaximumHeightRequest = double.PositiveInfinity;
                imageViewer.MaximumHeightRequest = maxViewerHeight;

                if (this.imagePath is null)
                {
                    imageViewer.HeightRequest = this.Height > 0
                        ? Math.Min(maxViewerHeight, this.Height * FOLDABLE_EMPTY_IMAGE_HEIGHT_RATIO)
                        : EMPTY_IMAGE_VIEWER_HEIGHT;
                }
                return;
            }

            imagePreviewBorder.MaximumHeightRequest = double.PositiveInfinity;
            imageViewer.MaximumHeightRequest = double.PositiveInfinity;

            if (this.imagePath is null)
            {
                imageViewer.HeightRequest = EMPTY_IMAGE_VIEWER_HEIGHT;
            }
        }

        /// <summary>
        /// Displays a loading overlay with the specified message to indicate that a process is in progress.
        /// </summary>
        /// <remarks>This method activates the loading overlay, starts the loading indicator animation,
        /// and announces the message for accessibility purposes.</remarks>
        /// <param name="text">The message to display on the loading overlay, providing context to the user about the ongoing operation.</param>
        private async Task UseLoadingOverlayAsync(String text)
        {
            loadingOverlayBorder.IsVisible = true;
            loadingOverlayLabel.Text = text;
            loadingOverlayLabel.Opacity = 0;

            pulsingDots.IsAnimating = true;
            SemanticScreenReader.Announce(text);

            // Fade the status label in with a short delay so the dots appear first.
            _ = DelayedLabelFadeInAsync();

            async Task DelayedLabelFadeInAsync()
            {
                await Task.Delay(150);
                await loadingOverlayLabel.FadeToAsync(1.0, 200, Easing.CubicOut);
            }
            (Color, Color) colors = ((Color)Application.Current!.Resources["SurfaceLight"], (Color)Application.Current!.Resources["SurfaceDark"]);

            if (Application.Current!.RequestedTheme == AppTheme.Light)
            {
                colors = (colors.Item2, colors.Item1);
            }

            while (loadingOverlayBorder.IsVisible)
            {
                await imagePreviewBorder.StrokeColorTo(colors.Item1, rate: 16, length: 850, easing: Easing.SinInOut);
                await imagePreviewBorder.StrokeColorTo(colors.Item2, rate: 16, length: 850, easing: Easing.SinInOut);
            }
            imagePreviewBorder.SetAppTheme<Brush>(
                Border.StrokeProperty,
                new SolidColorBrush((Color)Application.Current!.Resources["SurfaceLight"]), // Light
                new SolidColorBrush((Color)Application.Current!.Resources["SurfaceDark"])  // Dark
            );
        }

        /// <summary>
        /// Updates the loading overlay label text with a brief fade transition.
        /// Call this to show phased status messages during a long operation.
        /// </summary>
        private async Task UpdateLoadingStatusAsync(string text)
        {
            await loadingOverlayLabel.FadeToAsync(0, 120, Easing.CubicIn);
            loadingOverlayLabel.Text = text;
            await loadingOverlayLabel.FadeToAsync(1.0, 180, Easing.CubicOut);
            SemanticScreenReader.Announce(text);
        }

        /// <summary>
        /// Cycles through product-specific status messages during the sorting operation,
        /// making the wait feel purposeful rather than static.
        /// </summary>
        private async Task CycleSortingMessagesAsync(CancellationToken token)
        {
            try
            {
                // Show the mask message once if masking is active
                if (viewModel.UseSubjectMask || viewModel.UseCanny || viewModel.UseLumMask)
                {
                    await Task.Delay(2200, token);
                    if (token.IsCancellationRequested) return;

                    var maskMessage = (viewModel.UseSubjectMask, viewModel.UseCanny, viewModel.UseLumMask) switch
                    {
                        (true, false, false) => PixelsorterApp.Resources.Languages.AppStrings.CycleSortingMessagesApplyingSubjectMask,
                        (false, true, false) => PixelsorterApp.Resources.Languages.AppStrings.CycleSortingMessagesDetectingEdges,
                        (false, false, true) => PixelsorterApp.Resources.Languages.AppStrings.CycleSortingMessagesAnalyzingLuminance,
                        _ => PixelsorterApp.Resources.Languages.AppStrings.CycleSortingMessagesCombiningMasks
                    };

                    await UpdateLoadingStatusAsync(maskMessage);
                }

                // Cycle only between sort criterion and direction
                var directionText = viewModel.SelectedSortDirectionName;
                if (viewModel.SortingDirection == SortDirections.ArbitraryAngle)
                {
                    directionText = viewModel.ArbitraryAngleValueText;
                }
                var cycleMessages = new[]
            {
                    String.Format(PixelsorterApp.Resources.Languages.AppStrings.CycleSortingMessagesSortingBy,viewModel.SelectedSortByName),
                    String.Format(PixelsorterApp.Resources.Languages.AppStrings.CycleSortingMessagesArrangingPixels, directionText)
                };
                var index = 0;

                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(2200, token);
                    if (token.IsCancellationRequested) break;

                    await UpdateLoadingStatusAsync(cycleMessages[index]);
                    index = (index + 1) % cycleMessages.Length;
                }
            }
            catch (TaskCanceledException) { }
        }



        /// <summary>
        /// Handles taps on the image viewer and routes them to the load-image command.
        /// </summary>
        /// <param name="sender">The event source.</param>
        /// <param name="e">Event arguments.</param>
        private void LoadImage_Clicked(object? sender, EventArgs e)
        {
            if (viewModel.LoadImageCommand.CanExecute(null))
            {
                viewModel.LoadImageCommand.Execute(null);
            }
        }

        /// <summary>
        /// Opens the platform photo picker and loads the first selected image.
        /// </summary>
        private async Task LoadImageAsync()
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
            var results = await MediaPicker.PickPhotosAsync();
            var success = LoadImageFromPath(results[0].FullPath);
            if (!success)
            {
                var popup = new Toast()
                {
                    Title = PixelsorterApp.Resources.Languages.AppStrings.common_dngErrorMessage,
                    IconText = MaterialSymbolsFont.Error,
                    IconColor = Colors.Red,
                };

                await IPopupService.Current.PushAsync(popup, waitUntilClosed: false);
                SemanticScreenReader.Announce("Can't load RAW Images (dng files)");
                await Task.Delay(PopupAutoDismissTime);
                await IPopupService.Current.PopAsync(popup);
                await LoadImageAsync();
            }
            ArrowOverlayColor.Clear();
            ArrowOverlayColor.TrimExcess();
        }

        private string? sortedImagePath; // Path to the temporarily saved sorted image

        /// <summary>
        /// Sorts the currently loaded image using current view model settings.
        /// </summary>
        private async Task SortAsync()
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
            if (this.imagePath is null) // Check if we have a file path
                return;

            // Sort button press micro-interaction — physical feel on tap
            await sortBtn.ScaleToAsync(0.95, 80, Easing.CubicOut);
            _ = sortBtn.ScaleToAsync(1.0, 100, Easing.SpringOut);

            _sortMessageCts?.Cancel();
            _sortMessageCts = new CancellationTokenSource();
            var messageCts = _sortMessageCts;
            bool sortSucceeded = false;

            using (new BusyScope(
                onStart: () =>
                {
                    ToggleUiForSorting(false);
                    _ = UseLoadingOverlayAsync(PixelsorterApp.Resources.Languages.AppStrings.CycleSortingMessagesReadingPixelData);
                    _ = CycleSortingMessagesAsync(messageCts.Token);
                },
                onComplete: () =>
                {
                    messageCts.Cancel();
                    pulsingDots.IsAnimating = false;
                    loadingOverlayLabel.Opacity = 0;
                    loadingOverlayBorder.IsVisible = false;
                    ToggleUiForSorting(true);

                }))


                try
                {
                    var maskToUse = await imageProcessingService.BuildMaskAsync(
                        this.imagePath,
                        viewModel.UseSubjectMask,
                        viewModel.UseCanny,
                        viewModel.UseSubtractMasks,
                        viewModel.UseInvertedSubjectMask,
                        viewModel.SubjectDetectionSensitivityNormalized,
                        viewModel.SubjectMaskPadding,
                        viewModel.UseLumMask,
                        viewModel.LumMaskThreshold,
                        viewModel.UseInvertedLumMask,
                        viewModel.CannyThreshold);

                    sortedImagePath = await imageProcessingService.SortImageAsync(
                        this.imagePath,
                        viewModel.SortingCriterion ?? SortBy.GetAllSortingCriteria().Values.First(),
                        viewModel.SortingDirection,
                        maskToUse,
                        viewModel.ArbitraryAngleValue);

                    sortSucceeded = true;

                    // Final status — shown once before revealing the result
                    messageCts.Cancel();

                    // Back on the UI thread — safe to update UI elements.
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        imageViewer.ShowImage(sortedImagePath);
                        var captionInfo = BuildSortCaption();
                        imageCaptions.Add(captionInfo);
                        imagePaths.Add(sortedImagePath);
                        currentDisplayedImageIndex = imagePaths.Count - 1;

                        var captionText = captionInfo.GetLocalizedText();
                        viewModel.CurrentCaption = captionText;
                        SemanticProperties.SetDescription(whatIsThisLabel, $"Current image caption: {captionText}");
                        SemanticProperties.SetDescription(imageViewer, $"Image preview. {captionText}");
                        viewModel.IsSaveVisible = true;
                        viewModel.IsSaveEnabled = true;
                        HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);

                        var sortByName = viewModel.SelectedSortByName;
                        var directionName = viewModel.SelectedSortDirectionName;
                        SemanticScreenReader.Announce($"Sorted by {sortByName}, {directionName}. Swipe to compare with original.");
                    });
                }
                catch (Exception ex)
                {
                    // Handle exceptions (e.g., show an alert)
                    await DisplayAlertAsync(PixelsorterApp.Resources.Languages.AppStrings.common_Error, String.Format(PixelsorterApp.Resources.Languages.AppStrings.SortAsync_AnErrorOccurredExMessage, ex.Message), PixelsorterApp.Resources.Languages.AppStrings.common_OK);
                    SemanticScreenReader.Announce($"Error: {ex.Message}");
                }

            // Completion reveal — after the overlay is dismissed
            if (sortSucceeded)
            {
                // Brief pause to let the overlay dismiss settle
                await Task.Delay(50);
                _ = imagePreviewBorder.PlaySuccessPulseAsync();
            }
        }

        /// <summary>
        /// Saves the currently focused image to the device gallery.
        /// </summary>
        private async Task SaveAsync()
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
            var focusedImagePath = GetFocusedImagePath();

            if (string.IsNullOrEmpty(focusedImagePath) || !File.Exists(focusedImagePath))
            {
                await DisplayAlertAsync(PixelsorterApp.Resources.Languages.AppStrings.common_Error, PixelsorterApp.Resources.Languages.AppStrings.SaveAsync_NoImageAvailableToSave, PixelsorterApp.Resources.Languages.AppStrings.common_OK);
                SemanticScreenReader.Announce(PixelsorterApp.Resources.Languages.AppStrings.SaveAsync_NoImageAvailableToSave);
                return;
            }

            var fileName = $"pixelsorted_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            var result = await imageProcessingService.SaveImageToGalleryAsync(focusedImagePath, fileName);

            if (result)
            {
                var popup = new Toast()
                {
                    Title = PixelsorterApp.Resources.Languages.AppStrings.SaveAsync_ImageSaved,
                    IconText = MaterialSymbolsFont.Check_circle,
                    IconColor = Colors.Green
                };

                await IPopupService.Current.PushAsync(popup, waitUntilClosed: false);
                SemanticScreenReader.Announce("Image saved to gallery.");
                await Task.Delay(PopupAutoDismissTime);
                await IPopupService.Current.PopAsync(popup);
            }
            else
            {
                var popup = new Toast()
                {
                    Title = PixelsorterApp.Resources.Languages.AppStrings.SaveAsync_FailedToSaveImage,
                    IconText = MaterialSymbolsFont.Error,
                    IconColor = Colors.Red
                };

                await IPopupService.Current.PushAsync(popup, waitUntilClosed: false);
                SemanticScreenReader.Announce("Failed to save image");
                await Task.Delay(PopupAutoDismissTime);
                await IPopupService.Current.PopAsync(popup);
            }
        }

        private async Task ShareAsync()
        {
            HapticFeedback.Default.Perform(HapticFeedbackType.Click);
            try
            {
                var focusedImagePath = GetFocusedImagePath();
                if (string.IsNullOrEmpty(focusedImagePath) || !File.Exists(focusedImagePath))
                {
                    await DisplayAlertAsync(PixelsorterApp.Resources.Languages.AppStrings.common_Error, PixelsorterApp.Resources.Languages.AppStrings.ShareAsync_NoImageAvailableToShare, PixelsorterApp.Resources.Languages.AppStrings.common_OK);
                    SemanticScreenReader.Announce("No image available to share.");
                    return;
                }
                // Call the share service with the current image path
                await shareService.ShareImage(focusedImagePath);
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync(PixelsorterApp.Resources.Languages.AppStrings.common_Error, String.Format(PixelsorterApp.Resources.Languages.AppStrings.ShareAsync_ShareFailed, ex.Message), PixelsorterApp.Resources.Languages.AppStrings.common_OK);
            }
        }

        /// <summary>
        /// Validates and initializes subject masking when the user enables it.
        /// </summary>
        private async Task HandleSubjectMaskEnabledAsync()
        {
            if (suppressSubjectMaskChangeHandling)
            {
                return;
            }

            if (!viewModel.UseSubjectMask)
            {
                return;
            }

            bool netAccess = await CheckNetworkAccessAsync();
            if (!netAccess && !imageProcessingService.IsBackgroundMaskReady)
            {
                DisableSubjectMaskWithoutReentry();
                return;
            }

            if (!Preferences.Get("MaskingLicenseAccepted", false))
            {
                var popup = new ConfirmationPopup();
                var parameters = new Dictionary<string, object?>
                {
                    {"Title", PixelsorterApp.Resources.Languages.AppStrings.MaskingFeatureLicense_Title },
                    { "message", PixelsorterApp.Resources.Languages.AppStrings.MaskingFeatureLicense_Message },
                    { "ConfirmButton", PixelsorterApp.Resources.Languages.AppStrings.common_Accept },
                    { "CancelButton", PixelsorterApp.Resources.Languages.AppStrings.common_DontAccept }
                };

                bool response = await IPopupService.Current.PushAsync(popup, parameters);
                Preferences.Set("MaskingLicenseAccepted", response);

                if (!response)
                {
                    DisableSubjectMaskWithoutReentry();
                    return;
                }
            }

            if (!imageProcessingService.IsBackgroundMaskReady && netAccess)
            {
                using (new BusyScope(
                onStart: () =>
                {
                    ToggleUiForSorting(false);
                    _ = UseLoadingOverlayAsync(PixelsorterApp.Resources.Languages.AppStrings.Downloading);
                },
                onComplete: () =>
                {
                    pulsingDots.IsAnimating = false;
                    loadingOverlayLabel.Opacity = 0;
                    loadingOverlayBorder.IsVisible = false;
                    ToggleUiForSorting(true);

                }))

                    try
                    {
                        await imageProcessingService.DownloadBackgroundModelAsync();
                    }
                    catch (Exception)
                    {
                        await DisplayAlertAsync(
                            PixelsorterApp.Resources.Languages.AppStrings.DownloadFailed_Title,
                            PixelsorterApp.Resources.Languages.AppStrings.DownloadFailed_Message,
                            PixelsorterApp.Resources.Languages.AppStrings.common_OK);
                        DisableSubjectMaskWithoutReentry();
                        return;
                    }
                    finally
                    {
                        pulsingDots.IsAnimating = false;
                        loadingOverlayLabel.Opacity = 0;
                        loadingOverlayBorder.IsVisible = false;
                        viewModel.IsSortEnabled = true;
                    }
            }

        }

        /// <summary>
        /// Determines whether the device currently has internet access required for the masking feature.
        /// </summary>
        /// <remarks>If no internet connection is detected, an alert is displayed to inform the user that
        /// internet access is required to use the masking feature.</remarks>
        /// <returns>true if an internet connection is available; otherwise, false.</returns>
        private async Task<bool> CheckNetworkAccessAsync()
        {
            NetworkAccess accessType = Connectivity.Current.NetworkAccess;

            if (accessType != NetworkAccess.Internet)
            {
                await DisplayAlertAsync(PixelsorterApp.Resources.Languages.AppStrings.NoInternetConnection_Title, PixelsorterApp.Resources.Languages.AppStrings.NoInternetConnection_Message, PixelsorterApp.Resources.Languages.AppStrings.common_OK);
                return false;
            }
            return true;
        }

        /// <summary>
        /// Disables subject masking without reentering property-change handling logic.
        /// </summary>
        private void DisableSubjectMaskWithoutReentry()
        {
            suppressSubjectMaskChangeHandling = true;
            viewModel.UseSubjectMask = false;
            suppressSubjectMaskChangeHandling = false;
        }

        /// <summary>
        /// Toggles enabled state for sorting-related UI interactions.
        /// </summary>
        /// <param name="state"><see langword="true"/> to enable interactions; otherwise, <see langword="false"/>.</param>
        private void ToggleUiForSorting(bool state)
        {
            viewModel.IsSortEnabled = state;
            viewModel.IsInteractionEnabled = state;
            viewModel.IsSaveEnabled = state && currentDisplayedImageIndex > 0 && currentDisplayedImageIndex < imagePaths.Count;

        }

    }
}
