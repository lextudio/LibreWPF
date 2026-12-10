// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;

namespace System.Windows.Documents;

// The reader asks the registry for font substitutes, which only Windows has.
public sealed class RtfDocumentTests
{
    [Fact]
    public void Rtf_IsLoadedWithItsFormatting()
    {
        OwnDispatcherThread.Run(() =>
        {
            const string rtf = @"{\rtf1\ansi{\fonttbl{\f0\fnil\fcharset0 Arial;}}{\colortbl;\red255\green0\blue0;}\f0\fs24 plain \b bold\b0  \cf1 red\par second}";
            var document = new FlowDocument();
            var range = new TextRange(document.ContentStart, document.ContentEnd);
            range.Load(new MemoryStream(Encoding.ASCII.GetBytes(rtf)), DataFormats.Rtf);

            Assert.Equal("plain bold red\r\nsecond", range.Text.TrimEnd().ReplaceLineEndings("\r\n"));
            List<Run> runs = document.Blocks.OfType<Paragraph>().SelectMany(Runs).ToList();
            Assert.Equal(FontWeights.Bold, runs.Single(run => run.Text.Trim() == "bold").FontWeight);
            Assert.Equal(Colors.Red, ((SolidColorBrush)runs.Single(run => run.Text.Trim() == "red").Foreground).Color);
            Assert.All(runs, run => Assert.Equal("Arial", run.FontFamily.Source));
        });
    }

    [Fact]
    public void Rtf_SavedAndLoaded_KeepsTheText()
    {
        OwnDispatcherThread.Run(() =>
        {
            var source = new FlowDocument(new Paragraph(new Bold(new Run("one é 中"))));
            using var stream = new MemoryStream();
            new TextRange(source.ContentStart, source.ContentEnd).Save(stream, DataFormats.Rtf);
            stream.Position = 0;

            var target = new FlowDocument();
            var range = new TextRange(target.ContentStart, target.ContentEnd);
            range.Load(stream, DataFormats.Rtf);
            Assert.Equal("one é 中", range.Text.TrimEnd());
        });
    }

    private static IEnumerable<Run> Runs(Paragraph paragraph) => paragraph.Inlines.SelectMany(Runs);

    private static IEnumerable<Run> Runs(Inline inline) =>
        inline is Run run ? [run] : inline is Span span ? span.Inlines.SelectMany(Runs) : [];
}
