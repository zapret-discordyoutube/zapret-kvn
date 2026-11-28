<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Логи" Sub="Живой журнал приложения и ядер"><Button Content="Очистить" Command="{Binding ClearLogCmd}" Margin="0,0,8,0" Padding="14,6"/><Button Content="Сохранить" Command="{Binding SaveLogCmd}" Margin="0,0,8,0" Padding="14,6"/><Button Content="Диагностика для поддержки" Command="{Binding SaveDiagnosticsCmd}" Padding="14,6"/></PageHeader>
    <Grid Grid.Row="1" Margin="0,0,0,12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBox Text="{Txt LogQuery}" Hint="Поиск по тексту и источнику" Padding="10,7"/>
      <ComboBox Grid.Column="1" ItemsSource="{Binding LevelNames}" SelectedIndex="{Binding LogLevel, Mode=TwoWay}" Margin="8,0,0,0" Width="170"/>
      <StackPanel Grid.Column="2" Orientation="Horizontal" Margin="12,0,0,0" VerticalAlignment="Center"><TextBlock Text="Пауза" VerticalAlignment="Center" Margin="0,0,10,0"/><Toggle Bind="LogPaused"/></StackPanel>
    </Grid>
    <Border Grid.Row="2" Style="{StaticResource Card}" Padding="6">
      <ListView x:Name="LogList" ItemsSource="{Binding LogVisible}" SelectionMode="None">
        <ListView.ItemTemplate><DataTemplate>
          <StackPanel Orientation="Horizontal" Height="26"><TextBlock Text="{Binding Time}" Style="{StaticResource Mono}" Opacity="0.6" Width="72" VerticalAlignment="Center"/><TextBlock Text="{Binding Level}" Style="{StaticResource Mono}" FontWeight="SemiBold" Foreground="{Brush LevelBrush Level}" Width="52" VerticalAlignment="Center"/><TextBlock Text="{Binding Source}" Style="{StaticResource Mono}" Opacity="0.7" Width="70" VerticalAlignment="Center"/><TextBlock Text="{Binding Text}" Style="{StaticResource Mono}" VerticalAlignment="Center"/></StackPanel>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
  </Grid>
</UserControl>
