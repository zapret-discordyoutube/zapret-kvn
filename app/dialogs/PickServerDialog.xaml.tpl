<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel Width="500"><TextBox Text="{Txt Query}" Hint="Поиск: имя, провайдер, протокол" Margin="0,0,0,10"/>
    <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single" Height="330">
      <ListView.ItemTemplate><DataTemplate><Grid Height="40"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="80"/></Grid.ColumnDefinitions>
        <StackPanel VerticalAlignment="Center"><TextBlock Text="{Binding Name}"/><TextBlock Text="{Binding Group}" Style="{StaticResource Muted}"/></StackPanel>
        <Border Grid.Column="1" Style="{StaticResource Pill}" VerticalAlignment="Center" Margin="0,0,10,0"><TextBlock Text="{Binding Proto}" Style="{StaticResource Muted}"/></Border>
        <TextBlock Grid.Column="2" Text="{Binding PingText}" HorizontalAlignment="Right" VerticalAlignment="Center" FontWeight="SemiBold" Foreground="{Brush PingBrush PingKind}"/></Grid></DataTemplate></ListView.ItemTemplate></ListView></StackPanel>
</UserControl>
