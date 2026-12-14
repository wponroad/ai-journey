using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace AgentOrchestrator
{
    public interface ITool
    {
        /// <summary>
        /// 模型用它指定调哪个
        /// </summary>
        string Name { get; }
        /// <summary>
        /// 模型靠它决定用不用
        /// </summary>
        string Description { get; }
        /// <summary>
        /// 参数长什么样
        /// </summary>
        string ParametersSchema { get; }
        Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default);
    }

    public record ToolResult(bool Success, string Content)
    {
        public static ToolResult Ok(string content) => new(true, content);
        public static ToolResult Fail(string error) => new(false, error);
    }
}
