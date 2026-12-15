// The WinUI BindingPath parser (Microsoft, MIT) declares two parse-context fields of WinUI compiler types.
// XSG reads the parse tree itself, so these placeholders only let the parser compile.
namespace Microsoft.UI.Xaml.Markup.Compiler
{
    public sealed class BindPathStep { }

    public sealed class FunctionParam { }
}
