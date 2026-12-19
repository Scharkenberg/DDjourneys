namespace DDjourneys.Controls;

/// <summary>
/// One switch row of a settings card; the switch's screen-reader name is the title. <see cref="IsToggled"/> binds
/// two-way; a value the source refuses and notifies back moves the switch back.
/// </summary>
public sealed partial class SwitchRow : SettingRow
{
	public static readonly BindableProperty IsToggledProperty = BindableProperty.Create(nameof(IsToggled),
		typeof(bool), typeof(SwitchRow), false, BindingMode.TwoWay,
		propertyChanged: (row, _, value) => ((SwitchRow)row).Toggle.IsToggled = (bool)value);

	public SwitchRow() : base(new Switch { VerticalOptions = LayoutOptions.Center }) =>
		Toggle.Toggled += (_, e) => IsToggled = e.Value;

	public bool IsToggled { get => (bool)GetValue(IsToggledProperty); set => SetValue(IsToggledProperty, value); }

	private Switch Toggle => (Switch)Row.Children[1];

	protected override void ShowTitle(string? title)
	{
		base.ShowTitle(title);
		SemanticProperties.SetDescription(Toggle, title);
	}
}
