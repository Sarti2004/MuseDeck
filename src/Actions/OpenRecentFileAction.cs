using System.Diagnostics;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MuseDeck.Services;

namespace MuseDeck.Actions;

internal sealed class OpenRecentFileAction : IActionDefinition
{
	private const string IndexParameter = "index";
	private const int MaxIndex = 10;

	public string Id => "open-recent-file";

	public LocalizedText Name => Strings.Actions.OpenRecentFile.Name();

	public LocalizedText Description => Strings.Actions.OpenRecentFile.Description();

	public IReadOnlyList<ActionParameter> Parameters { get; } =
	[
		ActionParameter.Number(
			IndexParameter,
			label: Strings.Actions.OpenRecentFile.Index(),
			min: 1,
			max: MaxIndex,
			step: 1,
			defaultValue: 1),
	];

	public MacroDeckPlatform Platforms => MacroDeckPlatform.Windows | MacroDeckPlatform.MacOs | MacroDeckPlatform.Linux;

	public IActionExecutor CreateExecutor() => new Executor();

	internal static ActionResult Open(int position)
	{
		var recentFiles = RecentFiles.Read();
		if (recentFiles.Count < position)
		{
			return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.OpenRecentFile.NoFile());
		}

		var path = recentFiles[position - 1];
		if (!File.Exists(path))
		{
			return ActionResult.Failed(ActionErrorCodes.Unavailable, Strings.Actions.OpenRecentFile.NotFound(path));
		}

		try
		{
			if (OperatingSystem.IsLinux())
			{
				LinuxMuseScore.Open(path);
			}
			else
			{
				Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
			}

			return ActionResult.Success();
		}
		catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
		{
			return ActionResult.Failed(ActionErrorCodes.Unavailable, LocalizedText.FromLiteral(ex.Message));
		}
	}

	private sealed class Executor : IActionExecutor
	{
		public Task<ActionResult> ExecuteAsync(ActionExecutionContext context) =>
			Task.FromResult(Open(ActionParameters.ReadNumber(context.Parameters, IndexParameter, 1, MaxIndex, 1)));
	}
}
