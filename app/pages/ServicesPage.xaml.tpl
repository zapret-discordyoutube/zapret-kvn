<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Sub="Отдельный сервер для YouTube, ИИ и Telegram. Всё остальное идёт через основной сервер."/>
    <TextBlock Text="Включённый сервис записывается в конфиг sing-box (правила видны в «Маршрутизации»), «Авто» само выбирает лучший свободный сервер, закреплённый сервер действует, пока он отвечает. Выключение убирает ровно то, что записало приложение. Серверы WireGuard и AmneziaWG для сервисов пока не поддерживаются." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,14"/>
    <ItemsControl ItemsSource="{Binding Services.Rows}">
      <ItemsControl.ItemTemplate><DataTemplate>
        <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,0,0,10">
          <Grid>
            <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <StackPanel>
              <TextBlock Text="{Binding Title}" FontSize="16" FontWeight="SemiBold"/>
              <TextBlock Text="{Binding Covers}" Style="{StaticResource Muted}" Margin="0,2,0,0"/>
              <StackPanel Visibility="{Vis PickVisible}" Margin="0,10,0,0">
                <StackPanel Orientation="Horizontal" Spacing="8"><Border Width="24" Height="16" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Visibility="{Vis HasServerFlag}" VerticalAlignment="Center"><Image Source="{Brush FlagImage ServerCountry}" Stretch="UniformToFill"/></Border><TextBlock Text="{Binding ServerText}" VerticalAlignment="Center"/><Border Width="24" Height="16" CornerRadius="3" BorderThickness="1" BorderBrush="#33808080" Margin="10,0,0,0" Visibility="{Vis HasNowFlag}" VerticalAlignment="Center"><Image Source="{Brush FlagImage NowCountry}" Stretch="UniformToFill"/></Border><TextBlock Text="{Binding NowText}" Foreground="#2EC27E" Visibility="{Vis HasNow}" VerticalAlignment="Center"/></StackPanel>
                <StackPanel Orientation="Horizontal" Margin="0,8,0,0"><Button Content="Выбрать сервер" Command="{Binding PickCmd}" Padding="14,5"/><Button Content="Авто" Command="{Binding AutoCmd}" Padding="14,5" Margin="8,0,0,0" Visibility="{Vis Pinned}"/></StackPanel>
              </StackPanel>
            </StackPanel>
            <Toggle Bind="Enabled" Grid.Column="1" VerticalAlignment="Top"/>
          </Grid>
        </Border>
      </DataTemplate></ItemsControl.ItemTemplate>
    </ItemsControl>
  </StackPanel></ScrollViewer>
</UserControl>
