<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="900">
    <TextBlock Text="{Binding Status}" TextWrapping="Wrap" Margin="0,0,0,12"/>
    <ProgressBar IsIndeterminate="{Binding Running}" Visibility="{Vis Running}" Margin="0,0,0,10"/>
    <ItemsControl ItemsSource="{Binding Rows}">
      <ItemsControl.ItemTemplate><DataTemplate>
        <Grid Margin="0,4"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <StackPanel><TextBlock Text="{Binding Title}" FontWeight="SemiBold"/><TextBlock Text="{Binding Reason}" Foreground="{Brush VerdictBrush Kind}" TextWrapping="Wrap"/></StackPanel>
          <Button Grid.Column="1" Content="{Binding KeepText}" Command="{Binding KeepCmd}" IsEnabled="{Binding CanKeep}" Padding="14,5" VerticalAlignment="Center" Margin="12,0,0,0"/>
        </Grid>
      </DataTemplate></ItemsControl.ItemTemplate>
    </ItemsControl>
  </StackPanel>
</UserControl>
