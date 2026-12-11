using Microsoft.Maui.Handlers;
using Org.Ddjourneys.Map;

namespace DDjourneys.Platforms.Android;

/// <summary>
/// The native map as a MAUI view (Android): a host for <see cref="DdNativeMap"/> (MapLibre Native, Java source in
/// <c>Platforms/Android/NativeMap</c>). It speaks the map page's protocol: <see cref="Call"/> takes the page's
/// commands and JSON, <see cref="MessageReceived"/> hands on the page's messages, so <see cref="Controls.MapView"/>
/// drives either map the same way. Calls made before the native view exists wait for it.
/// </summary>
internal sealed class NativeMapView : Microsoft.Maui.Controls.View
{
	private readonly Queue<(string Command, string? Id, string? Json)> _pending = new();
	private DdNativeMap? _map;

	/// <summary>A message of the map (always on the main thread).</summary>
	public event Action<NativeMapView, string>? MessageReceived;

	public void Call(string command, string? id, string? json)
	{
		if (_map is { } map)
		{
			map.Call(command, id, json);
		}
		else
		{
			_pending.Enqueue((command, id, json));
		}
	}

	internal void Attach(DdNativeMap map)
	{
		_map = map;

		while (_pending.TryDequeue(out var call))
		{
			map.Call(call.Command, call.Id, call.Json);
		}
	}

	internal void Detach()
	{
		_map = null;
		_pending.Clear();
	}

	internal void Raise(string message) =>
		MessageReceived?.Invoke(this, message);
}

/// <summary>Creates the native map for <see cref="NativeMapView"/> and releases it the moment the view goes.</summary>
internal sealed class NativeMapHandler() : ViewHandler<NativeMapView, DdNativeMap>(Mapper)
{
	public static readonly IPropertyMapper<NativeMapView, NativeMapHandler> Mapper =
		new PropertyMapper<NativeMapView, NativeMapHandler>(ViewMapper);

	protected override DdNativeMap CreatePlatformView() =>
		new(Context, new Listener(this));

	protected override void ConnectHandler(DdNativeMap platformView)
	{
		base.ConnectHandler(platformView);

		VirtualView?.Attach(platformView);
	}

	protected override void DisconnectHandler(DdNativeMap platformView)
	{
		VirtualView?.Detach();

		// The GL surface, the tiles in memory and the style go now, not when the collector finds the peer.
		platformView.Destroy();

		base.DisconnectHandler(platformView);
	}

	private sealed class Listener(NativeMapHandler handler) : Java.Lang.Object, IDdMapListener
	{
		public void OnMessage(string? message) =>
			handler.VirtualView?.Raise(message ?? string.Empty);
	}
}
