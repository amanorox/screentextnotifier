using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DrawingRectangle = System.Drawing.Rectangle;

namespace ScreenTextNotifier.Views;

public partial class RegionSelectorWindow : Window
{
    private bool _selecting;
    private System.Windows.Point _start;
    private System.Windows.Point _current;
    private Matrix _toDevice = Matrix.Identity;

    public DrawingRectangle? SelectedRegion { get; private set; }

    public RegionSelectorWindow()
    {
        InitializeComponent();
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
        Loaded += RegionSelectorWindow_Loaded;
    }

    private void RegionSelectorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        PresentationSource? source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            _toDevice = source.CompositionTarget.TransformToDevice;
        }

        Activate();
        Focus();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _selecting = true;
        _start = e.GetPosition(SelectionCanvas);
        _current = _start;
        SelectedRegion = null;
        SelectionRectangle.Visibility = Visibility.Visible;
        SizeBadge.Visibility = Visibility.Visible;
        UpdateSelectionVisual();
        CaptureMouse();
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_selecting)
        {
            return;
        }

        _current = e.GetPosition(SelectionCanvas);
        UpdateSelectionVisual();
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_selecting)
        {
            return;
        }

        _current = e.GetPosition(SelectionCanvas);
        _selecting = false;
        ReleaseMouseCapture();
        SelectedRegion = ToPhysicalRectangle(_start, _current);

        if (SelectedRegion.Value.Width < 1 || SelectedRegion.Value.Height < 1)
        {
            SelectedRegion = null;
            return;
        }

        DialogResult = true;
        Close();
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }

    private void UpdateSelectionVisual()
    {
        double left = Math.Min(_start.X, _current.X);
        double top = Math.Min(_start.Y, _current.Y);
        double width = Math.Abs(_current.X - _start.X);
        double height = Math.Abs(_current.Y - _start.Y);

        Canvas.SetLeft(SelectionRectangle, left);
        Canvas.SetTop(SelectionRectangle, top);
        SelectionRectangle.Width = width;
        SelectionRectangle.Height = height;

        DrawingRectangle physical = ToPhysicalRectangle(_start, _current);
        SizeText.Text = $"{physical.Width} x {physical.Height}";
        Canvas.SetLeft(SizeBadge, Math.Min(left + 6, Math.Max(0, ActualWidth - 110)));
        Canvas.SetTop(SizeBadge, Math.Min(top + 6, Math.Max(0, ActualHeight - 32)));
    }

    private DrawingRectangle ToPhysicalRectangle(
        System.Windows.Point first,
        System.Windows.Point second)
    {
        System.Windows.Point firstScreenDip = PointToScreen(first);
        System.Windows.Point secondScreenDip = PointToScreen(second);
        System.Windows.Point firstDevice = _toDevice.Transform(firstScreenDip);
        System.Windows.Point secondDevice = _toDevice.Transform(secondScreenDip);

        int left = (int)Math.Floor(Math.Min(firstDevice.X, secondDevice.X));
        int top = (int)Math.Floor(Math.Min(firstDevice.Y, secondDevice.Y));
        int right = (int)Math.Ceiling(Math.Max(firstDevice.X, secondDevice.X));
        int bottom = (int)Math.Ceiling(Math.Max(firstDevice.Y, secondDevice.Y));
        return new DrawingRectangle(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}
