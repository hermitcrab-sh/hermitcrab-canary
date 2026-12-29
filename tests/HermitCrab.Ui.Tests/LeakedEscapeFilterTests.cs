using HermitCrab.Ui.Shell;

namespace HermitCrab.Ui.Tests;

[TestClass]
public sealed class LeakedEscapeFilterTests
{
    private static List<KeyPress> Feed(LeakedEscapeFilter filter, string keys, long start = 1000, long gap = 1)
    {
        var out_ = new List<KeyPress>();
        var at = start;
        foreach (var c in keys)
        {
            out_.AddRange(filter.Accept(KeyPress.Of(c), at));
            at += gap;
        }

        return out_;
    }

    [TestMethod]
    [DataRow("[1;2F", "Shift+End: F would fix a whole group")]
    [DataRow("[1;2A", "Shift+Up: A would fix everything")]
    [DataRow("[1;5A", "Ctrl+Up")]
    [DataRow("[A", "an arrow from a terminal ignoring application mode")]
    [DataRow("[15;2~", "Shift+F5")]
    public void A_leaked_sequence_is_dropped_whole(string keys, string why)
    {
        Feed(new LeakedEscapeFilter(), keys).Should().BeEmpty(why);
    }

    /// <summary>A digit is never held, so a pane switch (1 to 5) or a count acts at once. A leak that arrives without
    /// its [ (1;2F) gets through too: the rule that caught it is deferred while Consolonia keeps the [.</summary>
    [TestMethod]
    [DataRow("3")]
    [DataRow("12A")]
    [DataRow("1;2F")]
    [DataRow("15;2~")]
    public void Digits_come_out_at_once(string keys)
    {
        var filter = new LeakedEscapeFilter();
        foreach (var c in keys)
        {
            filter.Accept(KeyPress.Of(c), 1000).Select(k => k.Char).Should().Equal([c], $"{c} in {keys} isn't held");
        }
    }

    [TestMethod]
    public void Ordinary_keys_pass_straight_through_including_those_a_sequence_would_end_with()
    {
        Feed(new LeakedEscapeFilter(), "fFA1j").Select(k => k.Char).Should().Equal('f', 'F', 'A', '1', 'j');
    }

    [TestMethod]
    public void A_typed_bracket_comes_out_once_nothing_follows_it_in_time()
    {
        var filter = new LeakedEscapeFilter();
        filter.Accept(KeyPress.Of('['), 1000).Should().BeEmpty("it could be the start of a sequence");
        filter.Flush(1000 + LeakedEscapeFilter.WindowMilliseconds).Should().BeEmpty("still in time");

        filter.Flush(1001 + LeakedEscapeFilter.WindowMilliseconds).Select(k => k.Char).Should().Equal('[');
        filter.Flush(5000).Should().BeEmpty("it comes out only once");
    }

    [TestMethod]
    public void A_key_after_the_window_isnt_part_of_the_sequence()
    {
        var filter = new LeakedEscapeFilter();
        filter.Accept(KeyPress.Of('['), 1000);

        filter.Accept(KeyPress.Of('F'), 2000).Select(k => k.Char).Should().Equal(['[', 'F'], "a person typed [ and then F");
    }

    [TestMethod]
    public void A_named_key_ends_the_hold_and_both_come_out_in_order()
    {
        var filter = new LeakedEscapeFilter();
        filter.Accept(KeyPress.Of('['), 1000);

        var keys = filter.Accept(KeyPress.Named(KeyName.Enter), 1001);

        keys.Should().HaveCount(2);
        keys[0].Char.Should().Be('[');
        keys[1].Key.Should().Be(KeyName.Enter);
    }
}
