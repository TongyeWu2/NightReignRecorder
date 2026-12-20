namespace NightReignRecorder.Core;

/// <summary>Known service errors use local messages; never echo remote text or credentials.</summary>
public sealed class TencentServiceException : IOException
{
    public int Code { get; }
    public TimeSpan AutomaticRetryDelay { get; }
    public bool AccessLimited => Code is 400007 or 429;
    public TencentServiceException(int code) : base(code switch
    {
        400006 => "腾讯授权校验失败（400006），请检查本机保存的授权。",
        400007 => "腾讯接口访问额度或账号权益受限（400007）。本机评价已保留；重新授权不一定能解除此限制，请稍后重试或查看腾讯文档账号额度。",
        429 => "腾讯请求过于频繁（HTTP 429），已暂停自动重试，本机评价已保留。",
        _ => $"腾讯接口拒绝请求（业务码 {code}），请检查腾讯服务状态及文档权限。"
    })
    {
        Code=code;
        AutomaticRetryDelay=TimeSpan.FromMinutes(code==400007?30:code==429?5:1);
    }
}
