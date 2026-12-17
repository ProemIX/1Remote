using System.Windows;
using System.Windows.Controls;

namespace _1RM.Utils.Fluent
{
    public static class FluentSearchBoxHelper
    {
        public static readonly DependencyProperty ClearTargetProperty = DependencyProperty.RegisterAttached(
            "ClearTarget",
            typeof(TextBox),
            typeof(FluentSearchBoxHelper),
            new PropertyMetadata(null, OnClearTargetChanged));

        public static TextBox? GetClearTarget(Button button) => (TextBox?)button.GetValue(ClearTargetProperty);
        public static void SetClearTarget(Button button, TextBox? value) => button.SetValue(ClearTargetProperty, value);

        private static void OnClearTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Button button)
                return;

            button.Click -= OnClearButtonClick;
            if (e.NewValue is TextBox)
            {
                button.Click += OnClearButtonClick;
            }
        }

        private static void OnClearButtonClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && GetClearTarget(button) is TextBox tb)
            {
                tb.SetCurrentValue(TextBox.TextProperty, string.Empty);
                tb.Focus();
            }
        }
    }
}
