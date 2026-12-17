using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using _1RM.Service;
using Shawn.Utils;
using Shawn.Utils.Wpf;

namespace _1RM.View.Settings.Theme
{
    public class ThemeSettingViewModel : NotifyPropertyChangedBase
    {
        private readonly ConfigurationService _configurationService;
        private readonly ThemeService _themeService;

        public ThemeSettingViewModel(ConfigurationService configurationService, ThemeService themeService)
        {
            _configurationService = configurationService;
            _themeService = themeService;
            LoadOptions();
        }

        public class ThemeModeOption : NotifyPropertyChangedBase
        {
            public string Key { get; init; } = ThemeService.THEME_SYSTEM;
            public string ResourceKey { get; init; } = "Theme_System";
            public string Glyph { get; init; } = "\uE770";
            public string DisplayName => Application.Current?.TryFindResource(ResourceKey) as string ?? Key;
            public void Refresh() => RaisePropertyChanged(nameof(DisplayName));
        }

        public class FontFamilyOption : NotifyPropertyChangedBase
        {
            public string Value { get; init; } = string.Empty;
            public string? ResourceKey { get; init; }
            private string _fallbackName = string.Empty;
            public string DisplayName
            {
                get => ResourceKey != null ? (Application.Current?.TryFindResource(ResourceKey) as string ?? _fallbackName) : _fallbackName;
                init => _fallbackName = value;
            }
            public void Refresh() => RaisePropertyChanged(nameof(DisplayName));
        }

        public class FontSizeOption
        {
            public string Name { get; set; } = string.Empty;
            public int Size { get; set; }
        }

        public List<ThemeModeOption> ThemeOptions { get; private set; } = new();
        public List<string> ThemeList => _themeService.Themes.Keys.ToList();
        public List<FontSizeOption> FontSizeOptions { get; private set; } = new();
        public List<FontFamilyOption> FontFamilyOptions { get; private set; } = new();
        public List<string> FontFamilies => FontFamilyOptions.Select(x => x.Value).ToList();

        private void LoadOptions()
        {
            ThemeOptions = new List<ThemeModeOption>
            {
                new() { Key = ThemeService.THEME_SYSTEM, ResourceKey = "Theme_System", Glyph = "\uE770" },
                new() { Key = ThemeService.THEME_LIGHT, ResourceKey = "Theme_Light", Glyph = "\uE706" },
                new() { Key = ThemeService.THEME_DARK, ResourceKey = "Theme_Dark", Glyph = "\uE708" },
            };
            RaisePropertyChanged(nameof(ThemeOptions));

            var fonts = new List<FontFamilyOption>
            {
                new() { Value = string.Empty, ResourceKey = "Font_SystemDefault", DisplayName = "System default (Segoe UI Variable)" }
            };
            fonts.AddRange(Fonts.SystemFontFamilies
                .OrderBy(f => f.Source, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new FontFamilyOption { Value = f.Source, DisplayName = f.Source }));
            FontFamilyOptions = fonts;
            RaisePropertyChanged(nameof(FontFamilyOptions));
            RaisePropertyChanged(nameof(FontFamilies));

            FontSizeOptions = new List<FontSizeOption>
            {
                new() { Name = "11 px", Size = 11 },
                new() { Name = "12 px", Size = 12 },
                new() { Name = "13 px (Default)", Size = 13 },
                new() { Name = "14 px", Size = 14 },
                new() { Name = "16 px", Size = 16 },
                new() { Name = "18 px", Size = 18 },
                new() { Name = "20 px", Size = 20 },
            };
            RaisePropertyChanged(nameof(FontSizeOptions));
        }

        public string ThemeName
        {
            get => ThemeService.NormalizeThemeName(_configurationService.Theme.ThemeName);
            set
            {
                var normalized = ThemeService.NormalizeThemeName(value);
                if (SetAndNotifyIfChanged(ref _configurationService.Theme.ThemeName, normalized))
                {
                    _themeService.ApplyTheme(_configurationService.Theme);
                    _configurationService.Save();
                }
            }
        }

        public string FontFamily
        {
            get => ThemeService.IsSystemDefaultFont(_configurationService.Theme.FontFamily)
                ? string.Empty
                : _configurationService.Theme.FontFamily;
            set
            {
                var normalized = ThemeService.IsSystemDefaultFont(value) ? string.Empty : value;
                if (SetAndNotifyIfChanged(ref _configurationService.Theme.FontFamily, normalized))
                {
                    _themeService.ApplyTheme(_configurationService.Theme);
                    _configurationService.Save();
                }
            }
        }

        public FontSizeOption FontSize
        {
            get => FontSizeOptions.FirstOrDefault(x => x.Size == _configurationService.Theme.FontSize)
                   ?? FontSizeOptions.OrderBy(x => Math.Abs(x.Size - _configurationService.Theme.FontSize)).First();
            set
            {
                if (value == null) return;
                var v = Math.Clamp(value.Size, 10, 20);
                _configurationService.Theme.FontSize = v;
                RaisePropertyChanged();
                _themeService.ApplyTheme(_configurationService.Theme);
                _configurationService.Save();
            }
        }

        public void RefreshLocalizedLabels()
        {
            foreach (var opt in ThemeOptions) opt.Refresh();
            foreach (var f in FontFamilyOptions)
            {
                if (f.ResourceKey != null) f.Refresh();
            }
        }

        private RelayCommand? _cmdResetTheme;
        public RelayCommand CmdResetTheme => _cmdResetTheme ??= new RelayCommand(_ =>
        {
            _configurationService.Theme.ThemeName = ThemeService.THEME_SYSTEM;
            _configurationService.Theme.FontFamily = string.Empty;
            _configurationService.Theme.FontSize = ThemeService.DEFAULT_FONT_SIZE;
            RaisePropertyChanged(nameof(ThemeName));
            RaisePropertyChanged(nameof(FontFamily));
            RaisePropertyChanged(nameof(FontSize));
            _themeService.ApplyTheme(_configurationService.Theme);
            _configurationService.Save();
        });
    }
}
