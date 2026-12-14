namespace OhMatrix.Core.Model;

/// <summary>The read receipts of a chat, carried towards its older messages.</summary>
public static class Receipts {
    /// <summary>
    /// A read receipt covers every message before the one it sits on, but an
    /// engine may say only which receipts sit on a message. So they are
    /// carried back: each of my own messages that the server has is read by
    /// everyone whose receipt is on it or on a later message. Without this,
    /// a message looked unread as soon as the other person read a newer one.
    /// </summary>
    /// <param name="items">The messages, oldest first.</param>
    /// <returns>
    /// The messages with the receipts of the later ones over the earlier;
    /// one that needs no change is the one it was.
    /// </returns>
    public static List<TimelineItem> Spread(IReadOnlyList<TimelineItem> items)
    {
        var lines = new List<TimelineItem>(items);
        var seen = new HashSet<string>();
        var order = new List<string>();
        for (var i = lines.Count - 1; i >= 0; i--) {
            var line = lines[i];
            foreach (var user in line.ReadBy)
                if (seen.Add(user))
                    order.Add(user);
            if (!line.IsOwn || line.Sending || line.Failed || order.Count == 0)
                continue;
            if (line.Read && line.ReadBy.Count == order.Count &&
                line.ReadBy.All(seen.Contains))
                continue;
            lines[i] = line with {
                ReadBy = [.. order],
                Read = true
            };
        }

        return lines;
    }
}
