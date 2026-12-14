using OhMatrix.Core.Model;
using Xunit;

namespace OhMatrix.Tests.Model;

// The cases of receipts.test.ts of the TypeScript core.
public class ReceiptsTests {
    private static TimelineItem Message(string id, bool own = true,
        string sender = "@me:s", bool sending = false,
        params string[] readBy)
    {
        return new TimelineItem {
            Id = id,
            Body = id,
            IsOwn = own,
            SenderId = sender,
            Sending = sending,
            Read = own && readBy.Length > 0,
            ReadBy = readBy,
            Ts = 1,
        };
    }

    [Fact]
    public void A_receipt_on_a_later_message_marks_my_earlier_messages_read()
    {
        var lines = Receipts.Spread([
            Message("a"), Message("b"), Message("c", readBy: "@bob:s")
        ]);
        Assert.Equal(["@bob:s"], lines[0].ReadBy);
        Assert.Equal(["@bob:s"], lines[1].ReadBy);
        Assert.Equal(["@bob:s"], lines[2].ReadBy);
        Assert.True(lines[0].Read);
        Assert.True(lines[1].Read);
    }

    [Fact]
    public void
        A_receipt_on_another_persons_message_covers_my_messages_before_it()
    {
        var lines = Receipts.Spread([
            Message("a"),
            Message("b", own: false, sender: "@bob:s", readBy: "@bob:s"),
            Message("c")
        ]);
        Assert.Equal(["@bob:s"], lines[0].ReadBy);
        Assert.Empty(lines[2].ReadBy);
        Assert.False(lines[2].Read);
    }

    [Fact]
    public void Each_message_has_the_readers_at_or_after_it()
    {
        var lines = Receipts.Spread([
            Message("a", readBy: "@cy:s"),
            Message("b", readBy: "@bob:s"),
            Message("c")
        ]);
        Assert.Equal(["@bob:s", "@cy:s"],
            [.. lines[0].ReadBy.OrderBy(u => u)]);
        Assert.Equal(["@bob:s"], lines[1].ReadBy);
        Assert.Empty(lines[2].ReadBy);
    }

    [Fact]
    public void A_message_being_sent_is_never_read_and_a_right_one_is_the_same()
    {
        var a = Message("a", readBy: "@bob:s");
        var lines = Receipts.Spread([
            a, Message("p", sending: true), Message("z", readBy: "@bob:s")
        ]);
        Assert.Same(a, lines[0]);
        Assert.Empty(lines[1].ReadBy);
        Assert.False(lines[1].Read);
    }
}
