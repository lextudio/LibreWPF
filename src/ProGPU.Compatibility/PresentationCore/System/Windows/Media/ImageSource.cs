namespace System.Windows.Media;

// WPF's ImageSource is a Freezable (through Animatable). ProGPU.Wpf compiles against this assembly but runs on
// LibreWPF's real PresentationCore too, so an ImageSource it derives must be able to override CreateInstanceCore.
public abstract class ImageSource : Freezable
{
}
