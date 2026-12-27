using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

/// <summary>The feature's module scope (Current, Configure, the carried pad) is static, so its tests run one class at a time.</summary>
[CollectionDefinition("notes feature")]
public sealed class NotesCollection { }
