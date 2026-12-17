using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace _1RM.Utils.Fluent
{
    public enum FluentTransitionMode
    {
        None = 0,
        Fade = 1,
        SubtleDown = 2,
        Entrance = 3,
        Flyout = 4,
        Dialog = 5,
        Launcher = 6
    }

    /// <summary>
    /// Lightweight, GPU-composited Windows 11 Fluent 2 motion primitives for WPF.
    /// Animates RenderTransform, Opacity, and isolated template dimensions (never frozen DynamicResource brushes)
    /// and automatically degrades to instant transitions when SystemParameters.ClientAreaAnimation is disabled.
    /// </summary>
    public static class FluentMotion
    {
        private static readonly KeySpline SplineDecelerate = CreateFrozenSpline(0.1, 0.9, 0.2, 1.0);
        private static readonly KeySpline SplineAccelerate = CreateFrozenSpline(0.7, 0.0, 1.0, 0.5);
        private static readonly KeySpline SplineStandard = CreateFrozenSpline(0.8, 0.0, 0.2, 1.0);

        private static readonly TimeSpan DurMicro = TimeSpan.FromMilliseconds(90);
        private static readonly TimeSpan DurFastOut = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan DurFast = TimeSpan.FromMilliseconds(150);
        private static readonly TimeSpan DurMedium = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan DurPointToPoint = TimeSpan.FromMilliseconds(240);

        public static bool IsAnimationEnabled => SystemParameters.ClientAreaAnimation;

        private static KeySpline CreateFrozenSpline(double x1, double y1, double x2, double y2)
        {
            var spline = new KeySpline(x1, y1, x2, y2);
            spline.Freeze();
            return spline;
        }

        #region Internal Per-Element State & Transform Slot

        private sealed class MotionTransformSlot
        {
            public ScaleTransform Scale { get; } = new(1.0, 1.0);
            public RotateTransform Rotate { get; } = new(0.0);
            public TranslateTransform Translate { get; } = new(0.0, 0.0);
            public TransformGroup Group { get; }

            public MotionTransformSlot()
            {
                Group = new TransformGroup();
                Group.Children.Add(Scale);
                Group.Children.Add(Rotate);
                Group.Children.Add(Translate);
            }
        }

        private sealed class MotionState
        {
            public MotionTransformSlot? Slot;
            public int EntranceGen;
            public long LastEntranceTick;
            public bool ScaleXInitialized;
            public bool ScaleYInitialized;

            // ToggleSwitch subscriptions
            public bool ToggleEventsAttached;
            public bool ToggleDescriptorsAttached;
            public EventHandler? ToggleUpdateHandler;

            // NavIndicator state
            public bool NavEventsAttached;
            public bool NavSyncQueued;
            public bool HasPositioned;
            public double CurrentY;
            public readonly List<FrameworkElement> TrackedNavItems = new();
            public EventHandler? NavTagHandler;

            // ContentTransition state
            public bool ContentEventsAttached;
            public bool ContentDescriptorAttached;
            public EventHandler? ContentChangedHandler;
            public object? LastContent;
            public bool HasLoadedOnce;
            public bool StartedEmpty;
        }

        private static readonly DependencyProperty MotionStateProperty = DependencyProperty.RegisterAttached(
            "MotionState",
            typeof(MotionState),
            typeof(FluentMotion),
            new PropertyMetadata(null));

        private static MotionState GetOrCreateState(DependencyObject obj)
        {
            var state = (MotionState?)obj.GetValue(MotionStateProperty);
            if (state == null)
            {
                state = new MotionState();
                obj.SetValue(MotionStateProperty, state);
            }
            return state;
        }

        private static MotionTransformSlot GetOrAttachSlot(UIElement element, bool centerOrigin = false)
        {
            var state = GetOrCreateState(element);
            if (state.Slot != null)
            {
                if (centerOrigin)
                {
                    element.RenderTransformOrigin = new Point(0.5, 0.5);
                }
                return state.Slot;
            }

            var slot = new MotionTransformSlot();
            state.Slot = slot;
            if (centerOrigin)
            {
                element.RenderTransformOrigin = new Point(0.5, 0.5);
            }

            var existing = element.RenderTransform;
            if (existing == null || existing == Transform.Identity || existing.Value.IsIdentity)
            {
                element.RenderTransform = slot.Group;
            }
            else if (existing is TransformGroup existingGroup && !existingGroup.IsFrozen)
            {
                existingGroup.Children.Add(slot.Group);
            }
            else
            {
                var wrapper = new TransformGroup();
                wrapper.Children.Add(existing);
                wrapper.Children.Add(slot.Group);
                element.RenderTransform = wrapper;
            }

            return slot;
        }

        private static DoubleAnimationUsingKeyFrames CreateSplineAnim(double? from, double to, TimeSpan duration, KeySpline spline, bool freeze = true)
        {
            var anim = new DoubleAnimationUsingKeyFrames();
            if (from.HasValue)
            {
                anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(from.Value, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            }
            anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(duration), spline));
            if (freeze)
            {
                anim.Freeze();
            }
            return anim;
        }

        private static void AnimateDouble(IAnimatable target, DependencyProperty dp, double to, TimeSpan duration, KeySpline spline, double? from = null)
        {
            if (duration <= TimeSpan.Zero || !IsAnimationEnabled)
            {
                target.BeginAnimation(dp, null);
                if (target is DependencyObject d)
                {
                    d.SetValue(dp, to);
                }
                return;
            }

            var anim = CreateSplineAnim(from, to, duration, spline, freeze: true);
            target.BeginAnimation(dp, anim, HandoffBehavior.SnapshotAndReplace);
        }

        private static void PlayTransition(FrameworkElement target, FluentTransitionMode mode, bool debounce = true)
        {
            if (mode == FluentTransitionMode.None)
                return;

            var state = GetOrCreateState(target);
            long now = Environment.TickCount64;
            if (debounce && now - state.LastEntranceTick < 40)
                return;
            state.LastEntranceTick = now;

            int gen = ++state.EntranceGen;

            if (!IsAnimationEnabled)
            {
                ResetEntranceVisual(target, state);
                return;
            }

            double fromY = 0;
            double fromScale = 1.0;
            TimeSpan opacityDur;
            TimeSpan motionDur;

            switch (mode)
            {
                case FluentTransitionMode.Fade:
                    opacityDur = TimeSpan.FromMilliseconds(140);
                    motionDur = TimeSpan.Zero;
                    break;
                case FluentTransitionMode.SubtleDown:
                    fromY = -6;
                    opacityDur = TimeSpan.FromMilliseconds(130);
                    motionDur = TimeSpan.FromMilliseconds(170);
                    break;
                case FluentTransitionMode.Entrance:
                    fromY = 12;
                    opacityDur = TimeSpan.FromMilliseconds(160);
                    motionDur = TimeSpan.FromMilliseconds(220);
                    break;
                case FluentTransitionMode.Flyout:
                    fromY = -8;
                    opacityDur = TimeSpan.FromMilliseconds(105);
                    motionDur = TimeSpan.FromMilliseconds(150);
                    break;
                case FluentTransitionMode.Dialog:
                    fromY = 6;
                    fromScale = 0.965;
                    opacityDur = TimeSpan.FromMilliseconds(140);
                    motionDur = TimeSpan.FromMilliseconds(190);
                    break;
                case FluentTransitionMode.Launcher:
                    fromY = -10;
                    fromScale = 0.985;
                    opacityDur = TimeSpan.FromMilliseconds(120);
                    motionDur = TimeSpan.FromMilliseconds(160);
                    break;
                default:
                    return;
            }

            bool hasMotion = motionDur > TimeSpan.Zero && (Math.Abs(fromY) > 0.01 || Math.Abs(fromScale - 1.0) > 0.001);
            var opacityAnim = CreateSplineAnim(0.0, 1.0, opacityDur, SplineDecelerate, freeze: hasMotion);
            if (!hasMotion)
            {
                opacityAnim.Completed += (_, _) =>
                {
                    if (state.EntranceGen == gen)
                    {
                        target.SetCurrentValue(UIElement.OpacityProperty, 1.0);
                        target.BeginAnimation(UIElement.OpacityProperty, null);
                    }
                };
            }
            target.BeginAnimation(UIElement.OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);

            if (!hasMotion)
                return;

            var slot = GetOrAttachSlot(target, centerOrigin: Math.Abs(fromScale - 1.0) > 0.001);
            var primaryAnim = CreateSplineAnim(fromY, 0.0, motionDur, SplineDecelerate, freeze: false);
            primaryAnim.Completed += (_, _) =>
            {
                if (state.EntranceGen == gen)
                {
                    target.SetCurrentValue(UIElement.OpacityProperty, 1.0);
                    target.BeginAnimation(UIElement.OpacityProperty, null);
                    slot.Translate.Y = 0.0;
                    slot.Translate.BeginAnimation(TranslateTransform.YProperty, null);
                    if (Math.Abs(fromScale - 1.0) > 0.001)
                    {
                        slot.Scale.ScaleX = 1.0;
                        slot.Scale.ScaleY = 1.0;
                        slot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    }
                }
            };
            slot.Translate.BeginAnimation(TranslateTransform.YProperty, primaryAnim, HandoffBehavior.SnapshotAndReplace);

            if (Math.Abs(fromScale - 1.0) > 0.001)
            {
                var scaleAnim = CreateSplineAnim(fromScale, 1.0, motionDur, SplineDecelerate, freeze: true);
                slot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim, HandoffBehavior.SnapshotAndReplace);
                slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim, HandoffBehavior.SnapshotAndReplace);
            }
        }

        private static void ResetEntranceVisual(FrameworkElement target, MotionState state)
        {
            target.BeginAnimation(UIElement.OpacityProperty, null);
            target.SetCurrentValue(UIElement.OpacityProperty, 1.0);
            if (state.Slot != null)
            {
                state.Slot.Translate.BeginAnimation(TranslateTransform.YProperty, null);
                state.Slot.Translate.Y = 0.0;
                state.Slot.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                state.Slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                state.Slot.Scale.ScaleX = 1.0;
                state.Slot.Scale.ScaleY = 1.0;
            }
        }

        #endregion

        #region 1. ToggleSwitch (Win11 sliding + hover grow + press stretch + track cross-fade)

        public static readonly DependencyProperty ToggleSwitchProperty = DependencyProperty.RegisterAttached(
            "ToggleSwitch",
            typeof(bool),
            typeof(FluentMotion),
            new PropertyMetadata(false, OnToggleSwitchChanged));

        public static bool GetToggleSwitch(DependencyObject obj) => (bool)obj.GetValue(ToggleSwitchProperty);
        public static void SetToggleSwitch(DependencyObject obj, bool value) => obj.SetValue(ToggleSwitchProperty, value);

        private static readonly DependencyPropertyDescriptor IsCheckedDescriptor =
            DependencyPropertyDescriptor.FromProperty(ToggleButton.IsCheckedProperty, typeof(ToggleButton));

        private static readonly DependencyPropertyDescriptor IsPressedDescriptor =
            DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));

        private static void OnToggleSwitchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ToggleButton tb)
                return;

            var state = GetOrCreateState(tb);
            if (e.NewValue is true && !state.ToggleEventsAttached)
            {
                state.ToggleEventsAttached = true;
                state.ToggleUpdateHandler ??= (_, _) => UpdateToggleSwitch(tb, animate: tb.IsLoaded && tb.IsVisible);
                tb.Loaded += ToggleSwitch_Loaded;
                tb.Unloaded += ToggleSwitch_Unloaded;
                tb.IsVisibleChanged += ToggleSwitch_IsVisibleChanged;
                tb.MouseEnter += ToggleSwitch_PointerChanged;
                tb.MouseLeave += ToggleSwitch_PointerChanged;
                tb.IsEnabledChanged += ToggleSwitch_IsEnabledChanged;

                if (tb.IsLoaded)
                {
                    AttachToggleDescriptors(tb, state);
                    UpdateToggleSwitch(tb, animate: false);
                }
            }
            else if (e.NewValue is false && state.ToggleEventsAttached)
            {
                state.ToggleEventsAttached = false;
                tb.Loaded -= ToggleSwitch_Loaded;
                tb.Unloaded -= ToggleSwitch_Unloaded;
                tb.IsVisibleChanged -= ToggleSwitch_IsVisibleChanged;
                tb.MouseEnter -= ToggleSwitch_PointerChanged;
                tb.MouseLeave -= ToggleSwitch_PointerChanged;
                tb.IsEnabledChanged -= ToggleSwitch_IsEnabledChanged;
                DetachToggleDescriptors(tb, state);
            }
        }

        private static void ToggleSwitch_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton tb)
            {
                var state = GetOrCreateState(tb);
                AttachToggleDescriptors(tb, state);
                UpdateToggleSwitch(tb, animate: false);
            }
        }

        private static void ToggleSwitch_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton tb)
            {
                DetachToggleDescriptors(tb, GetOrCreateState(tb));
            }
        }

        private static void ToggleSwitch_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is ToggleButton tb && e.NewValue is true)
            {
                // Snap switches that were initially created inside a Collapsed subtree (e.g. Settings or OOBE step 2).
                UpdateToggleSwitch(tb, animate: false);
            }
        }

        private static void ToggleSwitch_PointerChanged(object sender, MouseEventArgs e)
        {
            if (sender is ToggleButton tb)
            {
                UpdateToggleSwitch(tb, animate: tb.IsLoaded && tb.IsVisible);
            }
        }

        private static void ToggleSwitch_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is ToggleButton tb)
            {
                UpdateToggleSwitch(tb, animate: false);
            }
        }

        private static void AttachToggleDescriptors(ToggleButton tb, MotionState state)
        {
            if (state.ToggleDescriptorsAttached || state.ToggleUpdateHandler == null)
                return;
            state.ToggleDescriptorsAttached = true;
            IsCheckedDescriptor?.AddValueChanged(tb, state.ToggleUpdateHandler);
            IsPressedDescriptor?.AddValueChanged(tb, state.ToggleUpdateHandler);
        }

        private static void DetachToggleDescriptors(ToggleButton tb, MotionState state)
        {
            if (!state.ToggleDescriptorsAttached || state.ToggleUpdateHandler == null)
                return;
            state.ToggleDescriptorsAttached = false;
            IsCheckedDescriptor?.RemoveValueChanged(tb, state.ToggleUpdateHandler);
            IsPressedDescriptor?.RemoveValueChanged(tb, state.ToggleUpdateHandler);
        }

        private static void UpdateToggleSwitch(ToggleButton tb, bool animate)
        {
            if (tb.Template == null || tb.Template.FindName("SwitchKnob", tb) is not Border knob)
            {
                tb.ApplyTemplate();
                if (tb.Template?.FindName("SwitchKnob", tb) is not Border appliedKnob)
                    return;
                knob = appliedKnob;
            }
            var trackOn = tb.Template.FindName("SwitchTrackOn", tb) as Border;

            bool isChecked = tb.IsChecked == true;
            bool isEnabled = tb.IsEnabled;
            bool isPressed = isEnabled && tb.IsPressed;
            bool isHover = isEnabled && (tb.IsMouseOver || isPressed);

            // Inner track span inside 40x20 Grid with 1px outer border is [1, 39] (38px wide).
            double width = isPressed ? 17.0 : (isHover ? 14.0 : 12.0);
            double height = isHover ? 14.0 : 12.0;
            double x = isChecked
                ? (isPressed ? 20.0 : (isHover ? 23.0 : 24.0))
                : (isHover ? 3.0 : 4.0);
            double trackOpacity = isChecked ? 1.0 : 0.0;

            var translate = knob.RenderTransform as TranslateTransform;
            if (translate == null || translate.IsFrozen)
            {
                translate = new TranslateTransform(x, 0.0);
                knob.RenderTransform = translate;
            }

            if (!animate || !IsAnimationEnabled)
            {
                translate.BeginAnimation(TranslateTransform.XProperty, null);
                translate.X = x;
                knob.BeginAnimation(FrameworkElement.WidthProperty, null);
                knob.Width = width;
                knob.BeginAnimation(FrameworkElement.HeightProperty, null);
                knob.Height = height;
                if (trackOn != null)
                {
                    trackOn.BeginAnimation(UIElement.OpacityProperty, null);
                    trackOn.Opacity = trackOpacity;
                }
                return;
            }

            AnimateDouble(translate, TranslateTransform.XProperty, x, DurFast, SplineDecelerate);
            AnimateDouble(knob, FrameworkElement.WidthProperty, width, DurFastOut, SplineDecelerate);
            AnimateDouble(knob, FrameworkElement.HeightProperty, height, DurFastOut, SplineDecelerate);
            if (trackOn != null)
            {
                AnimateDouble(trackOn, UIElement.OpacityProperty, trackOpacity, DurFast, SplineDecelerate);
            }
        }

        #endregion

        #region 2. NavigationView Connected Selection Pill

        public static readonly DependencyProperty UseExternalNavIndicatorProperty = DependencyProperty.RegisterAttached(
            "UseExternalNavIndicator",
            typeof(bool),
            typeof(FluentMotion),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

        public static bool GetUseExternalNavIndicator(DependencyObject obj) => (bool)obj.GetValue(UseExternalNavIndicatorProperty);
        public static void SetUseExternalNavIndicator(DependencyObject obj, bool value) => obj.SetValue(UseExternalNavIndicatorProperty, value);

        public static readonly DependencyProperty NavIndicatorTargetProperty = DependencyProperty.RegisterAttached(
            "NavIndicatorTarget",
            typeof(Border),
            typeof(FluentMotion),
            new PropertyMetadata(null, OnNavIndicatorTargetChanged));

        public static Border? GetNavIndicatorTarget(DependencyObject obj) => (Border?)obj.GetValue(NavIndicatorTargetProperty);
        public static void SetNavIndicatorTarget(DependencyObject obj, Border? value) => obj.SetValue(NavIndicatorTargetProperty, value);

        private static readonly DependencyPropertyDescriptor TagDescriptor =
            DependencyPropertyDescriptor.FromProperty(FrameworkElement.TagProperty, typeof(FrameworkElement));

        private static void OnNavIndicatorTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Panel panel)
                return;

            var state = GetOrCreateState(panel);
            if (e.NewValue is Border && !state.NavEventsAttached)
            {
                state.NavEventsAttached = true;
                SetUseExternalNavIndicator(panel, true);
                state.NavTagHandler ??= (_, _) => QueueNavSync(panel, state);
                panel.Loaded += NavPanel_Loaded;
                panel.Unloaded += NavPanel_Unloaded;
                panel.SizeChanged += NavPanel_SizeChanged;
                panel.IsVisibleChanged += NavPanel_IsVisibleChanged;

                if (panel.IsLoaded)
                {
                    AttachNavChildren(panel, state);
                    panel.Dispatcher.BeginInvoke(() => SyncNavIndicator(panel, animate: false), DispatcherPriority.Loaded);
                }
            }
            else if (e.NewValue == null && state.NavEventsAttached)
            {
                state.NavEventsAttached = false;
                SetUseExternalNavIndicator(panel, false);
                panel.Loaded -= NavPanel_Loaded;
                panel.Unloaded -= NavPanel_Unloaded;
                panel.SizeChanged -= NavPanel_SizeChanged;
                panel.IsVisibleChanged -= NavPanel_IsVisibleChanged;
                DetachNavChildren(state);
            }
        }

        private static void NavPanel_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is Panel panel)
            {
                AttachNavChildren(panel, GetOrCreateState(panel));
                panel.Dispatcher.BeginInvoke(() => SyncNavIndicator(panel, animate: false), DispatcherPriority.Loaded);
            }
        }

        private static void NavPanel_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is Panel panel)
            {
                DetachNavChildren(GetOrCreateState(panel));
            }
        }

        private static void NavPanel_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is Panel panel && panel.IsVisible)
            {
                SyncNavIndicator(panel, animate: false);
            }
        }

        private static void NavPanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is Panel panel && e.NewValue is true)
            {
                var state = GetOrCreateState(panel);
                state.HasPositioned = false;
                panel.Dispatcher.BeginInvoke(() => SyncNavIndicator(panel, animate: false), DispatcherPriority.Loaded);
            }
        }

        private static void AttachNavChildren(Panel panel, MotionState state)
        {
            DetachNavChildren(state);
            if (state.NavTagHandler == null)
                return;
            foreach (UIElement child in panel.Children)
            {
                if (child is FrameworkElement fe)
                {
                    TagDescriptor?.AddValueChanged(fe, state.NavTagHandler);
                    state.TrackedNavItems.Add(fe);
                }
            }
        }

        private static void DetachNavChildren(MotionState state)
        {
            if (state.NavTagHandler == null)
                return;
            foreach (var fe in state.TrackedNavItems)
            {
                TagDescriptor?.RemoveValueChanged(fe, state.NavTagHandler);
            }
            state.TrackedNavItems.Clear();
        }

        private static void QueueNavSync(Panel panel, MotionState state)
        {
            if (state.NavSyncQueued)
                return;
            state.NavSyncQueued = true;
            // Coalesce old-item Tag clear and new-item Tag="Selected" within the same binding cycle.
            panel.Dispatcher.BeginInvoke(() =>
            {
                state.NavSyncQueued = false;
                SyncNavIndicator(panel, animate: state.HasPositioned && panel.IsVisible);
            }, DispatcherPriority.Render);
        }

        private static void SyncNavIndicator(Panel panel, bool animate)
        {
            var pill = GetNavIndicatorTarget(panel);
            if (pill == null)
                return;

            var host = VisualTreeHelper.GetParent(pill) as UIElement;
            if (host == null)
                return;

            FrameworkElement? selected = null;
            foreach (UIElement child in panel.Children)
            {
                if (child is FrameworkElement fe && Equals(fe.Tag, "Selected") && fe.IsVisible)
                {
                    selected = fe;
                    break;
                }
            }

            if (selected == null || selected.ActualHeight <= 0)
            {
                AnimateDouble(pill, UIElement.OpacityProperty, 0.0, animate ? DurMicro : TimeSpan.Zero, SplineAccelerate);
                return;
            }

            double pillHeight = double.IsNaN(pill.Height) ? 16.0 : pill.Height;
            double targetY;
            try
            {
                targetY = selected.TranslatePoint(new Point(0, (selected.ActualHeight - pillHeight) / 2.0), host).Y;
            }
            catch
            {
                return;
            }

            var state = GetOrCreateState(panel);
            var slot = GetOrAttachSlot(pill, centerOrigin: true);

            if (!animate || !state.HasPositioned || !IsAnimationEnabled || Math.Abs(targetY - state.CurrentY) < 0.5)
            {
                slot.Translate.BeginAnimation(TranslateTransform.YProperty, null);
                slot.Translate.Y = targetY;
                slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                slot.Scale.ScaleY = 1.0;
                pill.BeginAnimation(UIElement.OpacityProperty, null);
                pill.Opacity = 1.0;
                state.CurrentY = targetY;
                state.HasPositioned = true;
                return;
            }

            double delta = Math.Abs(targetY - slot.Translate.Y);
            double peakScale = Math.Min(3.2, 1.0 + delta / 26.0);

            AnimateDouble(slot.Translate, TranslateTransform.YProperty, targetY, DurPointToPoint, SplineDecelerate);

            var stretch = new DoubleAnimationUsingKeyFrames();
            stretch.KeyFrames.Add(new SplineDoubleKeyFrame(peakScale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80)), SplineStandard));
            stretch.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(DurPointToPoint), SplineDecelerate));
            stretch.Freeze();
            slot.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, stretch, HandoffBehavior.SnapshotAndReplace);

            if (pill.Opacity < 0.99)
            {
                AnimateDouble(pill, UIElement.OpacityProperty, 1.0, DurMicro, SplineDecelerate);
            }

            state.CurrentY = targetY;
        }

        #endregion

        #region 3. ScaleXActive / ScaleYActive (Focus bottom bar & tab/nav pills)

        public static readonly DependencyProperty ScaleXActiveProperty = DependencyProperty.RegisterAttached(
            "ScaleXActive",
            typeof(bool),
            typeof(FluentMotion),
            new PropertyMetadata(false, OnScaleXActiveChanged));

        public static bool GetScaleXActive(DependencyObject obj) => (bool)obj.GetValue(ScaleXActiveProperty);
        public static void SetScaleXActive(DependencyObject obj, bool value) => obj.SetValue(ScaleXActiveProperty, value);

        public static readonly DependencyProperty ScaleYActiveProperty = DependencyProperty.RegisterAttached(
            "ScaleYActive",
            typeof(bool),
            typeof(FluentMotion),
            new PropertyMetadata(false, OnScaleYActiveChanged));

        public static bool GetScaleYActive(DependencyObject obj) => (bool)obj.GetValue(ScaleYActiveProperty);
        public static void SetScaleYActive(DependencyObject obj, bool value) => obj.SetValue(ScaleYActiveProperty, value);

        private static void OnScaleXActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement fe)
            {
                ApplyScaleAxis(fe, isX: true, active: e.NewValue is true);
            }
        }

        private static void OnScaleYActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement fe)
            {
                ApplyScaleAxis(fe, isX: false, active: e.NewValue is true);
            }
        }

        private static void ApplyScaleAxis(FrameworkElement fe, bool isX, bool active)
        {
            var state = GetOrCreateState(fe);
            var slot = GetOrAttachSlot(fe, centerOrigin: true);
            var scaleProp = isX ? ScaleTransform.ScaleXProperty : ScaleTransform.ScaleYProperty;
            bool wasInit = isX ? state.ScaleXInitialized : state.ScaleYInitialized;
            if (isX) state.ScaleXInitialized = true;
            else state.ScaleYInitialized = true;

            double targetScale = active ? 1.0 : 0.0;
            double targetOpacity = active ? 1.0 : 0.0;

            if (!fe.IsLoaded || !IsAnimationEnabled)
            {
                slot.Scale.BeginAnimation(scaleProp, null);
                slot.Scale.SetValue(scaleProp, targetScale);
                fe.BeginAnimation(UIElement.OpacityProperty, null);
                fe.Opacity = targetOpacity;
                return;
            }

            double? fromScale = (!wasInit && active) ? 0.0 : null;
            double? fromOpacity = (!wasInit && active) ? 0.0 : null;
            AnimateDouble(slot.Scale, scaleProp, targetScale, active ? DurFast : DurFastOut, active ? SplineDecelerate : SplineAccelerate, fromScale);
            AnimateDouble(fe, UIElement.OpacityProperty, targetOpacity, DurMicro, active ? SplineDecelerate : SplineAccelerate, fromOpacity);
        }

        #endregion

        #region 4. ChevronAngle / SmoothWidth / RevealOnActive / FadeActive

        public static readonly DependencyProperty ChevronAngleProperty = DependencyProperty.RegisterAttached(
            "ChevronAngle",
            typeof(double),
            typeof(FluentMotion),
            new PropertyMetadata(0.0, OnChevronAngleChanged));

        public static double GetChevronAngle(DependencyObject obj) => (double)obj.GetValue(ChevronAngleProperty);
        public static void SetChevronAngle(DependencyObject obj, double value) => obj.SetValue(ChevronAngleProperty, value);

        private static void OnChevronAngleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe)
                return;

            double angle = (double)e.NewValue;
            var slot = GetOrAttachSlot(fe, centerOrigin: true);
            if (!fe.IsLoaded || !fe.IsVisible || !IsAnimationEnabled)
            {
                slot.Rotate.BeginAnimation(RotateTransform.AngleProperty, null);
                slot.Rotate.Angle = angle;
                return;
            }
            AnimateDouble(slot.Rotate, RotateTransform.AngleProperty, angle, DurFast, SplineDecelerate);
        }

        public static readonly DependencyProperty SmoothWidthProperty = DependencyProperty.RegisterAttached(
            "SmoothWidth",
            typeof(double),
            typeof(FluentMotion),
            new PropertyMetadata(double.NaN, OnSmoothWidthChanged));

        public static double GetSmoothWidth(DependencyObject obj) => (double)obj.GetValue(SmoothWidthProperty);
        public static void SetSmoothWidth(DependencyObject obj, double value) => obj.SetValue(SmoothWidthProperty, value);

        private static void OnSmoothWidthChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe)
                return;

            double target = (double)e.NewValue;
            if (double.IsNaN(target) || target < 0)
                return;

            if (!fe.IsLoaded || !fe.IsVisible || !IsAnimationEnabled || double.IsNaN(fe.Width))
            {
                fe.BeginAnimation(FrameworkElement.WidthProperty, null);
                fe.Width = target;
                return;
            }
            AnimateDouble(fe, FrameworkElement.WidthProperty, target, DurMedium, SplineDecelerate);
        }

        public static readonly DependencyProperty RevealOnActiveProperty = DependencyProperty.RegisterAttached(
            "RevealOnActive",
            typeof(bool),
            typeof(FluentMotion),
            new PropertyMetadata(false, OnRevealOnActiveChanged));

        public static bool GetRevealOnActive(DependencyObject obj) => (bool)obj.GetValue(RevealOnActiveProperty);
        public static void SetRevealOnActive(DependencyObject obj, bool value) => obj.SetValue(RevealOnActiveProperty, value);

        private static void OnRevealOnActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe)
                return;

            bool active = e.NewValue is true;
            fe.IsHitTestVisible = active;
            ApplyOpacityFade(fe, active ? 1.0 : 0.0, active ? TimeSpan.FromMilliseconds(110) : DurMicro);
        }

        public static readonly DependencyProperty FadeActiveProperty = DependencyProperty.RegisterAttached(
            "FadeActive",
            typeof(bool),
            typeof(FluentMotion),
            new PropertyMetadata(false, OnFadeActiveChanged));

        public static bool GetFadeActive(DependencyObject obj) => (bool)obj.GetValue(FadeActiveProperty);
        public static void SetFadeActive(DependencyObject obj, bool value) => obj.SetValue(FadeActiveProperty, value);

        private static void OnFadeActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement fe)
            {
                bool active = e.NewValue is true;
                ApplyOpacityFade(fe, active ? 1.0 : 0.0, active ? DurMicro : TimeSpan.FromMilliseconds(120));
            }
        }

        private static void ApplyOpacityFade(FrameworkElement fe, double targetOpacity, TimeSpan duration)
        {
            if (!fe.IsLoaded || !IsAnimationEnabled)
            {
                fe.BeginAnimation(UIElement.OpacityProperty, null);
                fe.Opacity = targetOpacity;
                return;
            }
            AnimateDouble(fe, UIElement.OpacityProperty, targetOpacity, duration, SplineDecelerate);
        }

        #endregion

        #region 5. ContentTransition / EntranceOnChange / VisibilityEntrance / WindowEntrance

        public static readonly DependencyProperty ContentTransitionProperty = DependencyProperty.RegisterAttached(
            "ContentTransition",
            typeof(FluentTransitionMode),
            typeof(FluentMotion),
            new PropertyMetadata(FluentTransitionMode.None, OnContentTransitionChanged));

        public static FluentTransitionMode GetContentTransition(DependencyObject obj) => (FluentTransitionMode)obj.GetValue(ContentTransitionProperty);
        public static void SetContentTransition(DependencyObject obj, FluentTransitionMode value) => obj.SetValue(ContentTransitionProperty, value);

        private static readonly DependencyPropertyDescriptor ContentDescriptor =
            DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl));

        private static void OnContentTransitionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ContentControl cc)
                return;

            var state = GetOrCreateState(cc);
            var mode = (FluentTransitionMode)e.NewValue;
            if (mode != FluentTransitionMode.None && !state.ContentEventsAttached)
            {
                state.ContentEventsAttached = true;
                state.StartedEmpty = cc.Content == null;
                state.ContentChangedHandler ??= (_, _) =>
                {
                    if (cc.Content != null && !ReferenceEquals(cc.Content, state.LastContent))
                    {
                        state.LastContent = cc.Content;
                        if (cc.IsVisible && (state.HasLoadedOnce || state.StartedEmpty))
                        {
                            PlayTransition(cc, GetContentTransition(cc));
                        }
                    }
                    else if (cc.Content == null)
                    {
                        state.LastContent = null;
                    }
                };
                cc.Loaded += ContentControl_Loaded;
                cc.Unloaded += ContentControl_Unloaded;
                cc.IsVisibleChanged += ContentControl_IsVisibleChanged;

                if (cc.IsLoaded)
                {
                    state.LastContent = cc.Content;
                    state.HasLoadedOnce = true;
                    AttachContentDescriptor(cc, state);
                }
            }
            else if (mode == FluentTransitionMode.None && state.ContentEventsAttached)
            {
                state.ContentEventsAttached = false;
                cc.Loaded -= ContentControl_Loaded;
                cc.Unloaded -= ContentControl_Unloaded;
                cc.IsVisibleChanged -= ContentControl_IsVisibleChanged;
                DetachContentDescriptor(cc, state);
            }
        }

        private static void ContentControl_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is ContentControl cc)
            {
                var state = GetOrCreateState(cc);
                state.LastContent = cc.Content;
                state.HasLoadedOnce = true;
                AttachContentDescriptor(cc, state);
            }
        }

        private static void ContentControl_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is ContentControl cc)
            {
                DetachContentDescriptor(cc, GetOrCreateState(cc));
            }
        }

        private static void ContentControl_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is ContentControl cc && e.NewValue is true && cc.Content != null)
            {
                var state = GetOrCreateState(cc);
                if (state.HasLoadedOnce || state.StartedEmpty)
                {
                    state.LastContent = cc.Content;
                    PlayTransition(cc, GetContentTransition(cc));
                }
            }
        }

        private static void AttachContentDescriptor(ContentControl cc, MotionState state)
        {
            if (state.ContentDescriptorAttached || state.ContentChangedHandler == null)
                return;
            state.ContentDescriptorAttached = true;
            ContentDescriptor?.AddValueChanged(cc, state.ContentChangedHandler);
        }

        private static void DetachContentDescriptor(ContentControl cc, MotionState state)
        {
            if (!state.ContentDescriptorAttached || state.ContentChangedHandler == null)
                return;
            state.ContentDescriptorAttached = false;
            ContentDescriptor?.RemoveValueChanged(cc, state.ContentChangedHandler);
        }

        public static readonly DependencyProperty EntranceOnChangeProperty = DependencyProperty.RegisterAttached(
            "EntranceOnChange",
            typeof(object),
            typeof(FluentMotion),
            new PropertyMetadata(null, OnEntranceOnChangeChanged));

        public static object? GetEntranceOnChange(DependencyObject obj) => obj.GetValue(EntranceOnChangeProperty);
        public static void SetEntranceOnChange(DependencyObject obj, object? value) => obj.SetValue(EntranceOnChangeProperty, value);

        private static void OnEntranceOnChangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement fe && fe.IsLoaded && fe.IsVisible && !Equals(e.OldValue, e.NewValue))
            {
                PlayTransition(fe, FluentTransitionMode.Entrance);
            }
        }

        public static readonly DependencyProperty VisibilityEntranceProperty = DependencyProperty.RegisterAttached(
            "VisibilityEntrance",
            typeof(FluentTransitionMode),
            typeof(FluentMotion),
            new PropertyMetadata(FluentTransitionMode.None, OnVisibilityEntranceChanged));

        public static FluentTransitionMode GetVisibilityEntrance(DependencyObject obj) => (FluentTransitionMode)obj.GetValue(VisibilityEntranceProperty);
        public static void SetVisibilityEntrance(DependencyObject obj, FluentTransitionMode value) => obj.SetValue(VisibilityEntranceProperty, value);

        private static void OnVisibilityEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe)
                return;

            fe.IsVisibleChanged -= VisibilityEntrance_IsVisibleChanged;
            fe.Loaded -= VisibilityEntrance_Loaded;
            if ((FluentTransitionMode)e.NewValue != FluentTransitionMode.None)
            {
                fe.IsVisibleChanged += VisibilityEntrance_IsVisibleChanged;
                fe.Loaded += VisibilityEntrance_Loaded;
            }
        }

        private static void VisibilityEntrance_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || !fe.IsVisible)
                return;

            var mode = GetVisibilityEntrance(fe);
            if (mode is FluentTransitionMode.Flyout or FluentTransitionMode.Launcher or FluentTransitionMode.Dialog)
            {
                PlayTransition(fe, mode);
            }
        }

        private static void VisibilityEntrance_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not FrameworkElement fe || e.NewValue is not true)
                return;

            var mode = GetVisibilityEntrance(fe);
            bool animateBeforeLoaded = mode is FluentTransitionMode.Flyout or FluentTransitionMode.Launcher or FluentTransitionMode.Dialog;
            if (fe.IsLoaded || animateBeforeLoaded)
            {
                PlayTransition(fe, mode);
            }
        }

        public static readonly DependencyProperty WindowEntranceProperty = DependencyProperty.RegisterAttached(
            "WindowEntrance",
            typeof(FluentTransitionMode),
            typeof(FluentMotion),
            new PropertyMetadata(FluentTransitionMode.None, OnWindowEntranceChanged));

        public static FluentTransitionMode GetWindowEntrance(DependencyObject obj) => (FluentTransitionMode)obj.GetValue(WindowEntranceProperty);
        public static void SetWindowEntrance(DependencyObject obj, FluentTransitionMode value) => obj.SetValue(WindowEntranceProperty, value);

        private static void OnWindowEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Window window || window.AllowsTransparency)
                return;

            string typeName = window.GetType().Name;
            if (typeName is "MainWindowView" or "TabWindowView" or "FullScreenWindowView" or "LauncherWindowView")
                return;

            window.Loaded -= WindowEntrance_Loaded;
            if ((FluentTransitionMode)e.NewValue != FluentTransitionMode.None)
            {
                window.Loaded += WindowEntrance_Loaded;
            }
        }

        private static void WindowEntrance_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Window window || window.AllowsTransparency)
                return;

            var mode = GetWindowEntrance(window);
            if (window.Content is FrameworkElement content)
            {
                PlayTransition(content, mode);
            }
        }

        #endregion

        #region 6. InteractiveCard (hover lift + tactile press scale)

        public static readonly DependencyProperty InteractiveCardProperty = DependencyProperty.RegisterAttached(
            "InteractiveCard",
            typeof(bool),
            typeof(FluentMotion),
            new PropertyMetadata(false, OnInteractiveCardChanged));

        public static bool GetInteractiveCard(DependencyObject obj) => (bool)obj.GetValue(InteractiveCardProperty);
        public static void SetInteractiveCard(DependencyObject obj, bool value) => obj.SetValue(InteractiveCardProperty, value);

        private static void OnInteractiveCardChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe)
                return;

            fe.MouseEnter -= Card_MouseEnter;
            fe.MouseLeave -= Card_MouseLeave;
            fe.PreviewMouseLeftButtonDown -= Card_MouseDown;
            fe.PreviewMouseLeftButtonUp -= Card_MouseUp;

            if (e.NewValue is true)
            {
                fe.MouseEnter += Card_MouseEnter;
                fe.MouseLeave += Card_MouseLeave;
                fe.PreviewMouseLeftButtonDown += Card_MouseDown;
                fe.PreviewMouseLeftButtonUp += Card_MouseUp;
            }
        }

        private static void Card_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement fe && IsAnimationEnabled)
            {
                var slot = GetOrAttachSlot(fe, centerOrigin: true);
                AnimateDouble(slot.Translate, TranslateTransform.YProperty, -2.0, DurFast, SplineDecelerate);
            }
        }

        private static void Card_MouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                var slot = GetOrAttachSlot(fe, centerOrigin: true);
                AnimateDouble(slot.Translate, TranslateTransform.YProperty, 0.0, DurFast, SplineDecelerate);
                AnimateDouble(slot.Scale, ScaleTransform.ScaleXProperty, 1.0, DurFast, SplineDecelerate);
                AnimateDouble(slot.Scale, ScaleTransform.ScaleYProperty, 1.0, DurFast, SplineDecelerate);
            }
        }

        private static void Card_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && IsAnimationEnabled && !IsInsideButtonBase(e.OriginalSource as DependencyObject, fe))
            {
                var slot = GetOrAttachSlot(fe, centerOrigin: true);
                AnimateDouble(slot.Scale, ScaleTransform.ScaleXProperty, 0.98, TimeSpan.FromMilliseconds(80), SplineDecelerate);
                AnimateDouble(slot.Scale, ScaleTransform.ScaleYProperty, 0.98, TimeSpan.FromMilliseconds(80), SplineDecelerate);
            }
        }

        private static void Card_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                var slot = GetOrAttachSlot(fe, centerOrigin: true);
                AnimateDouble(slot.Scale, ScaleTransform.ScaleXProperty, 1.0, DurFast, SplineDecelerate);
                AnimateDouble(slot.Scale, ScaleTransform.ScaleYProperty, 1.0, DurFast, SplineDecelerate);
            }
        }

        private static bool IsInsideButtonBase(DependencyObject? current, DependencyObject stopAt)
        {
            while (current != null && !ReferenceEquals(current, stopAt))
            {
                if (current is ButtonBase)
                    return true;
                current = current is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return false;
        }

        #endregion
    }
}
