using System.Net.Http.Headers;
using System.Text.Json;

namespace GenshinValhalla.Services.Miyoushe;

internal sealed partial class CommunityClient
{
    private static readonly TimeSpan SubmitInterval = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan MaxCheckinWait = TimeSpan.FromSeconds(30);
    private readonly Dictionary<(string Account, string Host), DateTimeOffset> cooldowns = [];
    private long? lastSubmit;
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    private sealed class RateLimitedException(string stage, RetryConditionHeaderValue? retryAfter)
        : InvalidOperationException($"{stage}请求过于频繁，请稍后重试")
    {
        public TimeSpan? RetryAfter(DateTimeOffset now) => retryAfter?.Delta ?? (retryAfter?.Date - now);
    }

    private Task<JsonElement> GameRequest(Session user, string url, Func<bool>? active,
        SignGame? game = null, string? body = null, bool renew = true) =>
        CheckinRequest(user, url, () => Request(user, url, body, game, renew, checkin:true), active, submit:body!=null);

    // 签到逐项执行。两次提交之间的查询、网络耗时和人工验证都算入间隔。
    private async Task<T> CheckinRequest<T>(Session user, string url, Func<Task<T>> send,
        Func<bool>? active, bool submit = false)
    {
        var key = (user.Identity, new Uri(url).Host);
        int retries = 0;
        while (true)
        {
            if (active?.Invoke() == false) throw new OperationCanceledException();
            var wait = cooldowns.GetValueOrDefault(key) - Clock.GetUtcNow();
            if (wait > MaxCheckinWait) throw new InvalidOperationException("签到请求过于频繁，请稍后重试");
            if (submit && lastSubmit is long previous)
            {
                var remaining = SubmitInterval - Clock.GetElapsedTime(previous);
                if (remaining > wait) wait = remaining;
            }
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)), Clock);
                continue;
            }
            cooldowns.Remove(key);
            if (submit) lastSubmit = Clock.GetTimestamp();
            try { return await send(); }
            catch (RateLimitedException ex)
            {
                var now = Clock.GetUtcNow();
                var delay = ex.RetryAfter(now) ?? TimeSpan.FromSeconds(2 << retries);
                if (delay > TimeSpan.Zero) cooldowns[key] = now + delay;
                // 只重试只读请求。提交结果不明确时由调用方回查，绝不自动重发。
                if (submit || retries >= 2 || delay > MaxCheckinWait) throw;
                retries++;
            }
        }
    }
}
