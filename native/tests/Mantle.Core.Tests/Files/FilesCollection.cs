using Xunit;

namespace Mantle.Core.Tests.Files;

/// <summary>The feature's module scope (Current, Configure) is static, so its tests run one class at a time.</summary>
[CollectionDefinition("files feature")]
public sealed class FilesCollection { }
