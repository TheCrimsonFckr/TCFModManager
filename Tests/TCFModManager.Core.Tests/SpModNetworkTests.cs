using System.Text;
using System.Text.Json;
using TCFModManager.Core.SpModApi;
using Xunit;
using static TCFModManager.Core.Tests.PausingSpMod;

namespace TCFModManager.Core.Tests;

// OPEN-107 Q14: the copies on one PC count other PCs alike, and turning that on brings the other PCs' counts straight away.
public sealed class SpModNetworkTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("tcfmm-network-");
    private readonly SkippingClock _clock = new();

    public void Dispose() => _folder.Delete(recursive: true);

    private string ChoiceFile => Path.Combine(_folder.FullName, SpModUsage.NetworkFileName);

    private SpModUsage Copy(string name, bool counts = true) => new(_folder.FullName, name, _clock) { CountsNetwork = counts };

    private SpModUsage OtherPc(int sent)
    {
        var there = new SpModUsage(clock: _clock);
        for (var i = 0; i < sent; i++) there.Sent();
        return there;
    }

    private static bool? Tell(SpModUsage to, SpModUsage from, bool asks = false) => to.Heard(Encoding.UTF8.GetBytes(from.ToMessage(asks)));

    // ---- one choice for the PC ----

    [Fact]
    public void AChoiceIsEveryCopysAndStaysOverARestart()
    {
        var one = Copy("one");
        var two = Copy("two");
        Assert.Null(one.NetworkChoice);

        one.ChooseNetwork(true);
        Assert.True(two.NetworkChoice);
        two.ChooseNetwork(false);
        Assert.False(one.NetworkChoice);
        Assert.False(Copy("three").NetworkChoice);
    }

    [Fact]
    public void TheChoiceIsNotTakenForACount()
    {
        var one = Copy("one");
        one.ChooseNetwork(true);
        one.Sent();
        one.Save();

        Assert.Equal(1, Copy("two").Total);
        Assert.Single(_folder.GetFiles("*.json"));
        Assert.False(one.IsOff);
    }

    [Theory]
    [InlineData(" ON\r\n", true)]
    [InlineData("off", false)]
    [InlineData("", null)]
    [InlineData("perhaps", null)]
    public void AFileWrittenByHandIsRead(string text, bool? choice)
    {
        File.WriteAllText(ChoiceFile, text);

        Assert.Equal(choice, Copy("one").NetworkChoice);
    }

    [Fact]
    public void AChoiceThatCannotBeKeptIsThisCopysOwn()
    {
        Directory.CreateDirectory(ChoiceFile);
        var one = Copy("one");
        one.ChooseNetwork(true);

        Assert.True(one.NetworkChoice);
        Assert.Null(Copy("two").NetworkChoice);

        var nowhere = new SpModUsage(clock: _clock);
        nowhere.ChooseNetwork(true);
        Assert.True(nowhere.NetworkChoice);
    }

    // ---- what the copies on this PC have heard ----

    [Fact]
    public void ACopyOpenedLaterCountsWhatAnotherHasHeard()
    {
        var one = Copy("one");
        for (var i = 0; i < 136; i++) one.Sent();
        Tell(one, OtherPc(102));
        one.Save();

        var two = Copy("two");
        Assert.Equal((238, 238, 1), (one.Total, two.Total, two.NetworkCopies));

        two.CountsNetwork = false;
        Assert.Equal(136, two.Total);
    }

    [Fact]
    public void WhatBothHaveHeardIsCountedOnceAtItsHighest()
    {
        var there = OtherPc(5);
        var one = Copy("one");
        Tell(one, there);
        one.Save();
        there.Sent();
        var two = Copy("two");
        Tell(two, there);
        two.Save();
        _clock.Now += TimeSpan.FromSeconds(10);

        Assert.Equal((6, 6), (one.Total, two.Total));
    }

    [Fact]
    public void ACopyOnThisPcThatAnotherHeardOnTheNetworkIsNotAddedTwice()
    {
        // "one" heard "two" before "two" had a file here.
        var one = Copy("one");
        var two = Copy("two");
        two.Sent();
        Tell(one, two);
        one.Save();
        two.Save();
        _clock.Now += TimeSpan.FromSeconds(10);

        Assert.Equal((1, 1, 1), (one.Total, two.Total, Copy("three").Total));
    }

    [Fact]
    public void WhatAnotherHeardADayAgoIsNotCounted()
    {
        var one = Copy("one");
        Tell(one, OtherPc(3));
        one.Save();
        _clock.Now += TimeSpan.FromHours(26);

        var two = Copy("two");
        Assert.Equal((0, 0), (two.Total, two.NetworkCopies));
    }

    [Fact]
    public void ManyCopiesHeardADayAgoLeaveRoomForANewOne()
    {
        var one = Copy("one");
        for (var i = 0; i < 32; i++) Tell(one, OtherPc(1));
        one.Save();
        _clock.Now += TimeSpan.FromHours(26);

        var two = Copy("two");
        Assert.Equal(0, two.Total);
        Tell(two, OtherPc(3));
        Assert.Equal(3, two.Total);
    }

    // ---- asking ----

    [Fact]
    public void AnotherPcAnswersACopyThatAsksEvenOneItKnows()
    {
        var here = Copy("one");
        var there = OtherPc(1);
        Tell(there, here);

        Assert.False(Tell(there, here));
        Assert.True(Tell(there, here, asks: true));
        Assert.False(Tell(there, here));
    }

    [Fact]
    public void ItDoesNotAnswerItselfOrACopyOnItsOwnPc()
    {
        var one = Copy("one");
        var two = Copy("two");
        one.Sent();
        one.Save();
        two.Sent();
        two.Save();
        _clock.Now += TimeSpan.FromSeconds(10);

        Assert.False(Tell(one, one, asks: true));
        Assert.False(Tell(one, two, asks: true));
    }

    [Fact]
    public void AMessageFromBeforeThereWasAskingIsStillRead()
    {
        var hour = _clock.Now.ToUnixTimeSeconds() / 3600;
        var older = JsonSerializer.SerializeToUtf8Bytes(new { V = 1, Copies = new Dictionary<string, object> { ["older"] = new Dictionary<string, int> { [$"{hour}"] = 4 } } });
        var here = Copy("one");

        Assert.True(here.Heard(older));
        Assert.False(here.Heard(older));
        Assert.Equal(4, here.Total);
    }
}
