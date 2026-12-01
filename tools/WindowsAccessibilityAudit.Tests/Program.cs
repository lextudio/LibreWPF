using WindowsAccessibilityAudit;

int failures = 0;
void Check(BoundsStatus expected, double w, double h, bool empty, bool offscreen, bool supported)
{
    BoundsStatus actual = BoundsAudit.Classify(w, h, empty, offscreen, supported);
    if (actual != expected)
    {
        Console.Error.WriteLine(
            $"FAIL {w}x{h} empty={empty} offscreen={offscreen} supported={supported}: {actual} != {expected}");
        failures++;
    }
}

Check(BoundsStatus.Ok, 100, 20, false, false, true);
Check(BoundsStatus.Empty, 0, 20, false, false, true);
Check(BoundsStatus.Empty, 100, 0, false, false, true);
Check(BoundsStatus.Empty, double.NegativeInfinity, double.NegativeInfinity, true, false, true);
Check(BoundsStatus.Negative, -1, 20, false, false, true);
Check(BoundsStatus.Negative, 20, -1, false, false, true);
Check(BoundsStatus.Negative, double.NaN, 20, false, false, true);
Check(BoundsStatus.Empty, double.PositiveInfinity, 20, false, false, true);
Check(BoundsStatus.Ok, double.NegativeInfinity, double.NegativeInfinity, true, true, true);
Check(BoundsStatus.Unsupported, 0, 0, true, false, false);
Check(BoundsStatus.Ok, 0, 0, true, true, false);

void CheckFail(BoundsStatus status, bool interactive, bool expected)
{
    if (BoundsAudit.ShouldFail(status, interactive) != expected)
    {
        Console.Error.WriteLine($"FAIL ShouldFail({status}, {interactive}) != {expected}");
        failures++;
    }
}
CheckFail(BoundsStatus.Ok, true, false);
CheckFail(BoundsStatus.Empty, true, true);
CheckFail(BoundsStatus.Negative, true, true);
CheckFail(BoundsStatus.Unsupported, true, true);
CheckFail(BoundsStatus.Empty, false, false);
CheckFail(BoundsStatus.Unsupported, false, false);

if (failures == 0)
{
    Console.Error.WriteLine("PASS bounds classification");
    return 0;
}
return 1;
