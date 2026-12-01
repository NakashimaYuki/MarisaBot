using System.Text.Json;
using Marisa.Backend.OneBot;
using NUnit.Framework;

namespace Marisa.StartUp.Test;

public class OneBotForwardParserTest
{
    [Test]
    public void ParseForwardMessages_Should_Handle_Both_Node_And_Message_Shapes()
    {
        using var doc = JsonDocument.Parse("""
        {
          "messages": [
            {
              "type": "node",
              "data": {
                "name": "Alice",
                "uin": "1001",
                "time": 1732690000,
                "content": [
                  { "type": "text", "data": { "text": "第一条消息" } },
                  { "type": "image", "data": { "url": "https://example.com/a.png", "sub_type": "0" } }
                ]
              }
            },
            {
              "sender": { "user_id": 1002, "nickname": "Bob", "card": "Bob群名片" },
              "time": 1732690060,
              "message": [
                { "type": "text", "data": { "text": "附一个子转发" } },
                { "type": "forward", "data": { "id": "nested-1" } }
              ]
            }
          ]
        }
        """);

        var parsed = OneBotBackend.ParseForwardMessages(doc.RootElement);
        Assert.That(parsed.Count, Is.EqualTo(2));
        Assert.That(parsed[0].SenderName, Is.EqualTo("Alice"));
        Assert.That(parsed[0].Text, Is.EqualTo("第一条消息"));
        Assert.That(parsed[0].Images.Count, Is.EqualTo(1));
        Assert.That(parsed[0].Images[0].Url, Is.EqualTo("https://example.com/a.png"));

        Assert.That(parsed[1].SenderName, Is.EqualTo("Bob群名片"));
        Assert.That(parsed[1].Text, Is.EqualTo("附一个子转发"));
        Assert.That(parsed[1].NestedForwardIds, Is.EqualTo(new[] { "nested-1" }));
    }
}
