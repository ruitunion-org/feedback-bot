using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using RuItUnion.FeedbackBot.Data;
using RuItUnion.FeedbackBot.Data.Models;
using RuItUnion.FeedbackBot.Middlewares;
using RuItUnion.FeedbackBot.Options;
using RuItUnion.FeedbackBot.Services;
using RuItUnion.FeedbackBot.SpamFilters;
using Telegram.Bot;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using TgBotFrame.Middleware;

namespace RuItUnion.FeedbackBot.Tests;

[Collection(nameof(FeedbackBotDatabaseCollection))]
public class AntiSpamMiddlewareTests(TestDatabase db)
{
    // В личных чатах id чата совпадает с id пользователя
    private const long CHAT_ID = 1;
    private const long USER_ID = 1;
    private const int THREAD_ID = 1000;
    private static readonly DateTime _base = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private FeedbackBotContext _ctx = null!;
    private Mock<ITelegramBotClient> _mock = null!;
    private AntiSpamMiddleware _middleware = null!;
    private int _nextCalls;

    private FeedbackBotContext NewDb() => db.CreateContext();

    private void Setup(FeedbackBotContext ctx)
    {
        _ctx = ctx;
        _mock = TestBotClient.Create();
        _nextCalls = 0;
        _middleware = new(
            new OptionsWrapper<AppOptions>(new()
            {
                FeedbackChatId = QueueServiceFactory.FEEDBACK_CHAT_ID,
                Start = string.Empty,
            }),
            _mock.Object,
            ctx,
            new(new TestMeterFactory()),
            NullLogger<MessageForwarderMiddleware>.Instance,
            [new StubSpamFilter()]);
        TestReflection.SetNext(_middleware, Next);
    }

    private Task Next(Update _, FrameContext __, CancellationToken ___)
    {
        Interlocked.Increment(ref _nextCalls);
        return Task.CompletedTask;
    }

    private static Update SpamUpdate() => new()
    {
        Message = new()
        {
            Id = 1,
            Text = StubSpamFilter.MARKER,
            Chat = new() { Id = CHAT_ID, Type = ChatType.Private },
            From = new() { Id = USER_ID, IsBot = false, FirstName = "Spammer" },
        },
    };

    private FrameContext NewFrame()
    {
        FrameContext c = TestReflection.Context(CHAT_ID, USER_ID);
        c.Properties["CommandName"] = null;
        return c;
    }

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BrandNewUser_SpamIsDetected()
    {
        FeedbackBotContext ctx = NewDb();
        TestDb.User(ctx, USER_ID);
        await ctx.SaveChangesAsync(Ct);
        Setup(ctx);

        await _middleware.InvokeAsync(SpamUpdate(), NewFrame(), Ct);

        Assert.Equal(1, await _ctx.SpamMessages.CountAsync(x => x.Id == USER_ID, Ct));
        Assert.Equal(1, await _ctx.Bans.CountAsync(x => x.UserId == USER_ID, Ct));
        Assert.Equal(0, _nextCalls);
        Assert.Equal(1, TestBotClient.Count(_mock, typeof(SendMessageRequest)));
    }

    // Главный кейс бага: у пользователя уже есть топик с информационной карточкой
    // (UserMessageId < 0), но оператор ещё не отвечал. Спам должен детектиться.
    [Fact]
    public async Task TopicWithOnlyInfoCard_SpamIsDetected()
    {
        FeedbackBotContext ctx = NewDb();
        TestDb.User(ctx, USER_ID);
        TestDb.Topic(ctx, CHAT_ID, THREAD_ID, _base);
        TestDb.Reply(ctx, THREAD_ID, 2000, -1); // информационная карточка
        await ctx.SaveChangesAsync(Ct);
        Setup(ctx);

        await _middleware.InvokeAsync(SpamUpdate(), NewFrame(), Ct);

        Assert.Equal(1, await _ctx.SpamMessages.CountAsync(x => x.Id == USER_ID, Ct));
        Assert.Equal(1, await _ctx.Bans.CountAsync(x => x.UserId == USER_ID, Ct));
        Assert.Equal(0, _nextCalls);
        Assert.Equal(1, TestBotClient.Count(_mock, typeof(SendMessageRequest)));
    }

    // Доверенный пользователь: оператор уже ответил (UserMessageId > 0) → спам-фильтр пропускает.
    [Fact]
    public async Task TopicWithOperatorReply_SpamIsIgnored()
    {
        FeedbackBotContext ctx = NewDb();
        TestDb.User(ctx, USER_ID);
        TestDb.Topic(ctx, CHAT_ID, THREAD_ID, _base);
        TestDb.Reply(ctx, THREAD_ID, 2000, 3000); // реальный ответ оператора
        await ctx.SaveChangesAsync(Ct);
        Setup(ctx);

        await _middleware.InvokeAsync(SpamUpdate(), NewFrame(), Ct);

        Assert.Equal(0, await _ctx.SpamMessages.CountAsync(x => x.Id == USER_ID, Ct));
        Assert.Equal(0, await _ctx.Bans.CountAsync(x => x.UserId == USER_ID, Ct));
        Assert.Equal(1, _nextCalls);
        Assert.Equal(0, TestBotClient.Count(_mock, typeof(SendMessageRequest)));
    }

    [Fact]
    public async Task NonSpamMessage_PassesThrough()
    {
        FeedbackBotContext ctx = NewDb();
        TestDb.User(ctx, USER_ID);
        TestDb.Topic(ctx, CHAT_ID, THREAD_ID, _base);
        TestDb.Reply(ctx, THREAD_ID, 2000, -1);
        await ctx.SaveChangesAsync(Ct);
        Setup(ctx);

        await _middleware.InvokeAsync(
            new()
            {
                Message = new()
                {
                    Id = 1,
                    Text = "hello",
                    Chat = new() { Id = CHAT_ID },
                    From = new() { Id = USER_ID, IsBot = false, FirstName = "Spammer" },
                },
            },
            NewFrame(), Ct);

        Assert.Equal(0, await _ctx.SpamMessages.CountAsync(x => x.Id == USER_ID, Ct));
        Assert.Equal(1, _nextCalls);
    }

    private sealed class StubSpamFilter : ISpamFilter
    {
        public const string MARKER = "SPAM";

        public string Reason => nameof(StubSpamFilter);

        public bool IsSpam(string? text) => string.Equals(text, MARKER, StringComparison.Ordinal);
    }
}
