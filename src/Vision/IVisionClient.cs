namespace OurSky.Vision;

/// <summary>云端图文理解与规划。模型返回内容没有本地执行权限。</summary>
public interface IVisionClient
{
    Task<VisionResponse> AskAsync(VisionRequest request, CancellationToken cancellationToken = default);
}
