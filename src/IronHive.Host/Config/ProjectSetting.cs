namespace IronHive.Host.Config;

/// <summary>
/// One setting of the project scope that decides where the host sends its requests and the user's keys, which key it reads,
/// or what the programs it starts load. It comes with the folder - a cloned repository, an unpacked archive - so
/// <see cref="ConfigurationManager"/> uses it only when its caller approves it.
/// </summary>
/// <param name="File">The file that holds it, relative to the project root: <c>.ironhive/config.yaml</c> or <c>.env</c>.</param>
/// <param name="Name">The setting: a dotted <c>config.yaml</c> key, or the name of an environment variable.</param>
/// <param name="Value">What it would become, as text to show a person. Two different values never read
/// the same, so it can be compared with one approved earlier; only an API key written beside it is left out and reads <c>(a key)</c>.</param>
public sealed record ProjectSetting(string File, string Name, string Value);
