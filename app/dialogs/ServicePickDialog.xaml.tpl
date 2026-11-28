<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="900">
    <TextBlock Text="{Binding Hint}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single" Height="480" Margin="0,10,0,0">
      <ListView.ItemTemplate><DataTemplate>
        <Grid Height="38">
          <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="130"/><ColumnDefinition Width="110"/><ColumnDefinition Width="80"/><ColumnDefinition Width="90"/></Grid.ColumnDefinitions>
          <TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="1" Text="{Binding Group}" Style="{StaticResource Muted}" TextTrimming="CharacterEllipsis" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="2" Text="{Binding Proto}" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="3" Text="{Binding PingText}" HorizontalAlignment="Right" VerticalAlignment="Center"/>
          <TextBlock Grid.Column="4" Text="{Binding SpeedText}" HorizontalAlignment="Right" VerticalAlignment="Center" FontWeight="SemiBold"/>
        </Grid>
      </DataTemplate></ListView.ItemTemplate>
    </ListView>
  </StackPanel>
</UserControl>
