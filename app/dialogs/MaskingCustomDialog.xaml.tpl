<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="900">
    <TextBlock Text="{Binding Hint}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <TextBox Text="{Txt Text}" AcceptsReturn="True" TextWrapping="NoWrap" Height="520" FontFamily="Consolas" ScrollViewer.HorizontalScrollBarVisibility="Auto" ScrollViewer.VerticalScrollBarVisibility="Auto" Margin="0,8,0,0"/>
    <TextBlock Text="{Binding Errors}" Foreground="#E5484D" TextWrapping="Wrap" Margin="0,8,0,0"/>
  </StackPanel>
</UserControl>
