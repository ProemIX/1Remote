using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using _1RM.Utils.Fluent;
using Microsoft.Win32;

namespace _1RM.Service
{
    public class ThemeService
    {
        public const string THEME_SYSTEM = "System";
        public const string THEME_LIGHT = "Light";
        public const string THEME_DARK = "Dark";
        public const string DEFAULT_FONT_FAMILY_COMPOSITE = "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI";
        public const int DEFAULT_FONT_SIZE = 13;

        private readonly ResourceDictionary _appResourceDictionary;
        private static bool _systemEventsHooked;
        private static WeakReference<ThemeService>? _activeInstance;

        public ThemeConfig CurrentTheme { get; set; }
        public Dictionary<string, ThemeConfig> Themes { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ThemeService(ResourceDictionary appResourceDictionary, ThemeConfig defaultTheme)
        {
            _appResourceDictionary = appResourceDictionary;

            Themes[THEME_SYSTEM] = new ThemeConfig
            {
                ThemeName = THEME_SYSTEM,
                FontFamily = string.Empty,
                FontSize = DEFAULT_FONT_SIZE,
            };
            Themes[THEME_LIGHT] = new ThemeConfig
            {
                ThemeName = THEME_LIGHT,
                PrimaryMidColor = "#FFF3F3F3",
                PrimaryLightColor = "#FFFFFFFF",
                PrimaryDarkColor = "#FFEEEEEE",
                PrimaryTextColor = "#E4000000",
                AccentMidColor = "#FF0067C0",
                AccentLightColor = "#FF0078D4",
                AccentDarkColor = "#FF005A9E",
                AccentTextColor = "#FFFFFFFF",
                BackgroundColor = "#FFFAFAFA",
                BackgroundTextColor = "#E4000000",
                FontFamily = string.Empty,
                FontSize = DEFAULT_FONT_SIZE,
            };
            Themes[THEME_DARK] = new ThemeConfig
            {
                ThemeName = THEME_DARK,
                PrimaryMidColor = "#FF202020",
                PrimaryLightColor = "#FF2D2D2D",
                PrimaryDarkColor = "#FF1C1C1C",
                PrimaryTextColor = "#FFFFFFFF",
                AccentMidColor = "#FF60CDFF",
                AccentLightColor = "#FF99EBFF",
                AccentDarkColor = "#FF4CC2FF",
                AccentTextColor = "#FF000000",
                BackgroundColor = "#FF202020",
                BackgroundTextColor = "#FFFFFFFF",
                FontFamily = string.Empty,
                FontSize = DEFAULT_FONT_SIZE,
            };

            defaultTheme.ThemeName = NormalizeThemeName(defaultTheme.ThemeName);
            CurrentTheme = defaultTheme;
            _activeInstance = new WeakReference<ThemeService>(this);

            EnsureSystemEventsHooked();
            ApplyTheme(defaultTheme);
        }

        public static string NormalizeThemeName(string? name)
        {
            if (string.Equals(name, THEME_LIGHT, StringComparison.OrdinalIgnoreCase))
                return THEME_LIGHT;
            if (string.Equals(name, THEME_DARK, StringComparison.OrdinalIgnoreCase))
                return THEME_DARK;
            return THEME_SYSTEM;
        }

        public static bool IsSystemDefaultFont(string? name)
        {
            return string.IsNullOrWhiteSpace(name)
                   || string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(name, "System", StringComparison.OrdinalIgnoreCase);
        }

        private static void EnsureSystemEventsHooked()
        {
            if (_systemEventsHooked)
                return;
            _systemEventsHooked = true;

            FluentWindowHelper.SystemThemeChanged += OnSystemPreferenceChanged;
            SystemParameters.StaticPropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(SystemParameters.WindowGlassColor)
                    || args.PropertyName == nameof(SystemParameters.WindowGlassBrush))
                {
                    OnSystemPreferenceChanged();
                }
            };
            try
            {
                SystemEvents.UserPreferenceChanged += (_, args) =>
                {
                    if (args.Category == UserPreferenceCategory.General || args.Category == UserPreferenceCategory.Color)
                    {
                        OnSystemPreferenceChanged();
                    }
                };
            }
            catch
            {
                // ignored
            }
        }

        private static void OnSystemPreferenceChanged()
        {
            if (_activeInstance != null && _activeInstance.TryGetTarget(out var svc))
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                    return;
                dispatcher.BeginInvoke(() => svc.ApplyTheme(svc.CurrentTheme));
            }
        }

        public void ApplyTheme(ThemeConfig theme)
        {
            const string resourceTypeKey = "__Resource_Type_Key";
            const string resourceTypeValue = "__Resource_Type_Value=theme";

            var normalized = NormalizeThemeName(theme.ThemeName);
            theme.ThemeName = normalized;
            CurrentTheme = theme;

            var app = Application.Current;
#if NET9_0_OR_GREATER
            if (app != null)
            {
                var targetMode = normalized switch
                {
                    THEME_LIGHT => ThemeMode.Light,
                    THEME_DARK => ThemeMode.Dark,
                    _ => ThemeMode.System
                };
                if (app.ThemeMode != targetMode)
                {
                    app.ThemeMode = targetMode;
                }
            }
#endif

            bool isDark = FluentWindowHelper.IsEffectiveDarkMode();

            static Color ReadColor(Application? a, string brushKey, Color fallback)
            {
                if (a?.TryFindResource(brushKey) is SolidColorBrush scb)
                    return scb.Color;
                if (a?.TryFindResource(brushKey) is Color c)
                    return c;
                return fallback;
            }

            static SolidColorBrush MakeBrush(Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }

            static void SetKey(IDictionary rd, string key, object value)
            {
                rd[key] = value;
            }

            var bgColor = ReadColor(app, "ApplicationBackgroundColor", isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xFA, 0xFA, 0xFA));
            var primaryMidColor = ReadColor(app, "SolidBackgroundFillColorBase", isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3));
            var primaryDarkColor = ReadColor(app, "SolidBackgroundFillColorSecondary", isDark ? Color.FromRgb(0x1C, 0x1C, 0x1C) : Color.FromRgb(0xEE, 0xEE, 0xEE));
            var primaryLightColor = ReadColor(app, "ControlFillColorSecondary", isDark ? Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x80, 0xF9, 0xF9, 0xF9));
            var textPrimaryColor = ReadColor(app, "TextFillColorPrimary", isDark ? Colors.White : Color.FromArgb(0xE4, 0x00, 0x00, 0x00));
            var borderColor = ReadColor(app, "CardStrokeColorDefault", isDark ? Color.FromArgb(0x19, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0x00, 0x00, 0x00));

            var accentMidColor = ReadColor(app, "AccentFillColorDefaultBrush", isDark ? Color.FromRgb(0x60, 0xCD, 0xFF) : Color.FromRgb(0x00, 0x67, 0xC0));
            var accentLightColor = ReadColor(app, "AccentFillColorSecondaryBrush", accentMidColor);
            var accentDarkColor = ReadColor(app, "AccentFillColorTertiaryBrush", accentMidColor);
            var accentTextColor = ReadColor(app, "TextOnAccentFillColorPrimary", isDark ? Colors.Black : Colors.White);

            // Keep ThemeConfig hex strings synchronized for any legacy callers reading them
            theme.PrimaryMidColor = primaryMidColor.ToString();
            theme.PrimaryLightColor = primaryLightColor.ToString();
            theme.PrimaryDarkColor = primaryDarkColor.ToString();
            theme.PrimaryTextColor = textPrimaryColor.ToString();
            theme.AccentMidColor = accentMidColor.ToString();
            theme.AccentLightColor = accentLightColor.ToString();
            theme.AccentDarkColor = accentDarkColor.ToString();
            theme.AccentTextColor = accentTextColor.ToString();
            theme.BackgroundColor = bgColor.ToString();
            theme.BackgroundTextColor = textPrimaryColor.ToString();

            var rd = new ResourceDictionary();
            SetKey(rd, resourceTypeKey, resourceTypeValue);

            SetKey(rd, "PrimaryMidColor", primaryMidColor);
            SetKey(rd, "PrimaryLightColor", primaryLightColor);
            SetKey(rd, "PrimaryDarkColor", primaryDarkColor);
            SetKey(rd, "PrimaryTextColor", textPrimaryColor);
            SetKey(rd, "AccentMidColor", accentMidColor);
            SetKey(rd, "AccentLightColor", accentLightColor);
            SetKey(rd, "AccentDarkColor", accentDarkColor);
            SetKey(rd, "AccentTextColor", accentTextColor);
            SetKey(rd, "BackgroundColor", bgColor);
            SetKey(rd, "BackgroundTextColor", textPrimaryColor);
            SetKey(rd, "DefaultBorderColor", borderColor);
            SetKey(rd, "PrimaryColor", accentMidColor);
            SetKey(rd, "DarkPrimaryColor", accentDarkColor);

            SetKey(rd, "PrimaryMidBrush", MakeBrush(primaryMidColor));
            SetKey(rd, "PrimaryLightBrush", MakeBrush(primaryLightColor));
            SetKey(rd, "PrimaryDarkBrush", MakeBrush(primaryDarkColor));
            SetKey(rd, "PrimaryTextBrush", MakeBrush(textPrimaryColor));
            SetKey(rd, "AccentMidBrush", MakeBrush(accentMidColor));
            SetKey(rd, "AccentLightBrush", MakeBrush(accentLightColor));
            SetKey(rd, "AccentDarkBrush", MakeBrush(accentDarkColor));
            SetKey(rd, "AccentTextBrush", MakeBrush(accentTextColor));
            SetKey(rd, "BackgroundBrush", MakeBrush(bgColor));
            SetKey(rd, "BackgroundTextBrush", MakeBrush(textPrimaryColor));
            SetKey(rd, "DefaultBorderBrush", MakeBrush(borderColor));

            var font = GetFontFamily(theme.FontFamily);
            SetKey(rd, "GlobalFontFamily", font);
            theme.FontSize = Math.Clamp(theme.FontSize, 10, 20);
            double body = theme.FontSize;
            SetKey(rd, "GlobalFontSizeSmall", Math.Max(10.5, body - 1.5));
            SetKey(rd, "GlobalFontSizeBody", body);
            SetKey(rd, "GlobalFontSizeSubtitle", Math.Min(22.0, body + 2.0));
            SetKey(rd, "GlobalFontSizeTitle", Math.Min(28.0, body + 7.0));

            var existing = _appResourceDictionary.MergedDictionaries
                .Where(o => o?[resourceTypeKey]?.ToString() == resourceTypeValue)
                .ToArray();
            foreach (var old in existing)
            {
                _appResourceDictionary.MergedDictionaries.Remove(old);
            }
            _appResourceDictionary.MergedDictionaries.Add(rd);

            FluentWindowHelper.RefreshAllWindows();
        }

        private static FontFamily GetFontFamily(string? name)
        {
            if (IsSystemDefaultFont(name))
            {
                return new FontFamily(DEFAULT_FONT_FAMILY_COMPOSITE);
            }

            var match = Fonts.SystemFontFamilies.FirstOrDefault(x => string.Equals(x.Source, name, StringComparison.CurrentCultureIgnoreCase));
            if (match != null)
            {
                return new FontFamily($"{match.Source}, {DEFAULT_FONT_FAMILY_COMPOSITE}");
            }

            return new FontFamily(DEFAULT_FONT_FAMILY_COMPOSITE);
        }
    }
}
