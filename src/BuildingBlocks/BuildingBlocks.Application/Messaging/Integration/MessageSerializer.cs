using System.Text.Json;

namespace BuildingBlocks.Application.Messaging.Integration;

/// <summary>One JSON shape for every message on the wire: camelCase, web defaults (ADR-0006).</summary>
public static class MessageSerializer
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
