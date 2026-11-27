<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,16,36,24">
    <PageHeader Title="Маскировка" Sub="Обход блокировок без VPN-сервера: Zapret (winws2 и WinDivert)"/>
    <Row Icon="E768" Title="Запускать вместе с приложением" Desc="Обход включится сам при подключении"><Toggle Bind="Cfg.ZapretAuto"/></Row>
    <TextBlock Text="Пресеты" Style="{StaticResource Section}"/>
    <Border Style="{StaticResource Card}" Padding="8">
      <StackPanel>
        <StackPanel Orientation="Horizontal" Margin="8,4,8,8"><Button Content="{Binding SelectedPreset.ButtonText}" Command="{Binding TogglePresetCmd}" Style="{StaticResource PrimaryButton}" Padding="18,6" Margin="0,0,8,0"/><Button Content="Настроить" Command="{Binding TunePresetCmd}" Padding="14,6" Margin="0,0,8,0"/><Button x:Name="MoreBtn" Style="{StaticResource GhostButton}"><Icon Glyph="E712" Size="16"/></Button></StackPanel>
        <ListView ItemsSource="{Binding Presets}" SelectedItem="{Binding SelectedPreset, Mode=TwoWay}" SelectionMode="Single">
          <ListView.ItemTemplate><DataTemplate>
            <Grid Height="68" MinWidth="600"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <StackPanel VerticalAlignment="Center"><TextBlock Text="{Binding Name}" FontSize="15" FontWeight="SemiBold"/><TextBlock Text="{Binding Desc}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
              <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center" Margin="12,0,6,0"><Border Style="{StaticResource Pill}" Margin="0,0,8,0"><TextBlock Text="{Binding Engine}" Style="{StaticResource Muted}"/></Border><Border Style="{StaticResource Pill}" Padding="12,4"><TextBlock Text="{Binding State}" FontWeight="SemiBold"/></Border></StackPanel>
            </Grid></DataTemplate></ListView.ItemTemplate>
        </ListView>
      </StackPanel>
    </Border>
    <TextBlock Text="Как это работает" Style="{StaticResource Section}"/>
    <Border Style="{StaticResource Card}"><TextBlock TextWrapping="Wrap" Text="Пресет запускает winws2 с драйвером WinDivert и подменяет первые пакеты соединения, чтобы оборудование провайдера не распознало сайт. При остановке драйвер выгружается. Пресеты можно импортировать из .cmd-файлов других сборок Zapret." Style="{StaticResource Muted}" FontSize="13"/></Border>
  </StackPanel></ScrollViewer>
</UserControl>
