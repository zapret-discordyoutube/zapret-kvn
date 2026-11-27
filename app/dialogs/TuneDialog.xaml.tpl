<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel Width="420"><TextBlock Text="{Binding Preset}" FontSize="16" FontWeight="SemiBold" Margin="0,0,0,12"/>
    <TextBlock Text="{Binding FakeTtlText}"/><Slider Minimum="1" Maximum="20" Value="{Binding FakeTtl, Mode=TwoWay}" Margin="0,2,0,10"/>
    <TextBlock Text="{Binding SplitText}"/><Slider Minimum="1" Maximum="10" Value="{Binding SplitPos, Mode=TwoWay}" Margin="0,2,0,10"/>
    <TextBlock Text="{Binding RepeatsText}"/><Slider Minimum="1" Maximum="12" Value="{Binding Repeats, Mode=TwoWay}" Margin="0,2,0,10"/>
    <Grid><TextBlock Text="Автоматический TTL" VerticalAlignment="Center"/><Toggle Bind="Autottl" HorizontalAlignment="Right"/></Grid></StackPanel>
</UserControl>
