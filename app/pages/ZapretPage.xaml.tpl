<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Zapret" Sub="Обход блокировок: сайты и сам VPN-сервер">
      <Button Style="{StaticResource PrimaryButton}" Content="{Binding Zapret.ToggleText}" Command="{Binding Zapret.ToggleCmd}" IsEnabled="{Binding Zapret.Idle}" Padding="20,6"/>
    </PageHeader>
    <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,0,0,14">
      <StackPanel><TextBlock Text="{Binding Zapret.StatusTitle}" FontSize="16" FontWeight="SemiBold"/><TextBlock Text="{Binding Zapret.StatusSub}" Style="{StaticResource Muted}" Margin="0,4,0,0" TextWrapping="Wrap"/></StackPanel>
    </Border>
    <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,0,0,18">
      <Grid ColumnSpacing="14"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <StackPanel><TextBlock Text="Пресет для сайтов" FontWeight="SemiBold"/><TextBlock Text="{Binding Zapret.PresetName}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
        <Button Grid.Column="1" Command="{Binding GoCmd}" CommandParameter="zapret/presets" Padding="16,7" VerticalAlignment="Center"><StackPanel Orientation="Horizontal"><Icon Glyph="E8FD" Size="13" Margin="0,0,8,0" VerticalAlignment="Center"/><TextBlock Text="Выбрать пресет"/></StackPanel></Button>
      </Grid>
    </Border>
    <TextBlock Text="Обход для самого VPN-сервера" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <TextBlock Text="По умолчанию выключен: обход сам включается для TCP-сервера, который без него не отвечает, а с ним работает (и запоминается для этого сервера). Включённый здесь обход действует на все серверы этого вида; если он мешает серверу, для этого сервера он сам выключается." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,10"/>
    <Row Icon="E968" Title="TCP-серверы" Desc="{Binding Zapret.TcpHint}"><Button Command="{Binding Zapret.PickTcpCmd}" Padding="14,6" Margin="0,0,14,0" MinWidth="170" ToolTipService.ToolTip="{Binding Zapret.TcpStrategyName}"><TextBlock Text="{Binding Zapret.TcpStrategyName}" TextTrimming="CharacterEllipsis" MaxWidth="260"/></Button><Toggle Bind="Zapret.TcpEnabled"/></Row>
    <Row Icon="E968" Title="QUIC-серверы" Desc="{Binding Zapret.QuicHint}"><Button Command="{Binding Zapret.PickQuicCmd}" Padding="14,6" Margin="0,0,14,0" MinWidth="170" ToolTipService.ToolTip="{Binding Zapret.QuicStrategyName}"><TextBlock Text="{Binding Zapret.QuicStrategyName}" TextTrimming="CharacterEllipsis" MaxWidth="260"/></Button><Toggle Bind="Zapret.QuicEnabled"/></Row>
    <Row Icon="E968" Title="WireGuard" Desc="{Binding Zapret.WireguardHint}"><Button Command="{Binding Zapret.PickWireguardCmd}" Padding="14,6" Margin="0,0,14,0" MinWidth="170" ToolTipService.ToolTip="{Binding Zapret.WireguardStrategyName}"><TextBlock Text="{Binding Zapret.WireguardStrategyName}" TextTrimming="CharacterEllipsis" MaxWidth="260"/></Button><Toggle Bind="Zapret.WireguardEnabled"/></Row>
    <TextBlock Text="Правило для сервера добавляется поверх пресета, когда вы подключаетесь, и снимается при отключении. Если обход включён, VPN не запустится без него. Смена стратегии переподключает VPN." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,2,0,14"/>
    <Row Icon="E7E8" Title="Запускать вместе с приложением" Desc="Пресет для сайтов включается при старте"><Toggle Bind="Cfg.ZapretAutostart"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
