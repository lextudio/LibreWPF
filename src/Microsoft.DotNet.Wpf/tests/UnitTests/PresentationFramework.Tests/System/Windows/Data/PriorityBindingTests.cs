// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq;

namespace System.Windows.Data;

public sealed class PriorityBindingTests
{
    [Fact]
    public void Clone_CopiesEveryBinding()
    {
        PriorityBinding binding = new() { FallbackValue = "none" };
        binding.Bindings.Add(new Binding("First"));
        binding.Bindings.Add(new Binding("Second"));

        PriorityBinding clone = Assert.IsType<PriorityBinding>(binding.Clone(BindingMode.OneWay));

        Assert.Equal(["First", "Second"], clone.Bindings.Cast<Binding>().Select(b => b.Path.Path));
        Assert.All(clone.Bindings.Cast<Binding>(), b => Assert.Equal(BindingMode.OneWay, b.Mode));
        Assert.Equal("none", clone.FallbackValue);
    }
}
