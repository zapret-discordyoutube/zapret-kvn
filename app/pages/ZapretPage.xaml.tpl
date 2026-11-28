<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="Zapret" Sub="Обход блокировок: сайты и сам VPN-сервер">
      <Button Style="{StaticResource PrimaryButton}" Content="{Binding Zapret.ToggleText}" Command="{Binding Zapret.ToggleCmd}" IsEnabled="{Binding Zapret.Idle}" Padding="20,6"/>
    </PageHeader>
    <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,0,0,14">
      <StackPanel><TextBlock Text="{Binding Zapret.StatusTitle}" FontSize="16" FontWeight="SemiBold"/><TextBlock Text="{Binding Zapret.StatusSub}" Style="{StaticResource Muted}" Margin="0,4,0,0" TextWrapping="Wrap"/></StackPanel>
    </Border>
    <TextBlock Text="Пресет для сайтов" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Border Style="{StaticResource Card}" Padding="0" Margin="0,0,0,8">
      <ListView ItemsSource="{Binding Zapret.Presets}" SelectedItem="{Binding Zapret.Selected, Mode=TwoWay}" SelectionMode="Single" MaxHeight="300">
        <ListView.ItemTemplate><DataTemplate>
          <StackPanel Padding="4,8"><TextBlock Text="{Binding Name}" FontSize="14" FontWeight="SemiBold"/><TextBlock Text="{Binding Sub}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
    <StackPanel Orientation="Horizontal" Margin="0,0,0,18">
      <Button Content="Новый" Command="{Binding Zapret.NewCmd}" Padding="16,6" Margin="0,0,8,0"/>
      <Button Content="Править" Command="{Binding Zapret.EditCmd}" IsEnabled="{Binding Zapret.HasSelected}" Padding="16,6" Margin="0,0,8,0"/>
      <Button Content="Удалить" Command="{Binding Zapret.DeleteCmd}" IsEnabled="{Binding Zapret.HasSelected}" Padding="16,6"/>
    </StackPanel>
    <TextBlock Text="Обход для самого VPN-сервера" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <Row Icon="E968" Title="TCP-серверы" Desc="{Binding Zapret.TcpHint}"><Button Content="{Binding Zapret.TcpStrategyName}" Command="{Binding Zapret.PickTcpCmd}" Padding="14,6" Margin="0,0,14,0" MinWidth="170"/><Toggle Bind="Zapret.TcpEnabled"/></Row>
    <Row Icon="E968" Title="QUIC-серверы" Desc="{Binding Zapret.QuicHint}"><Button Content="{Binding Zapret.QuicStrategyName}" Command="{Binding Zapret.PickQuicCmd}" Padding="14,6" Margin="0,0,14,0" MinWidth="170"/><Toggle Bind="Zapret.QuicEnabled"/></Row>
    <Row Icon="E968" Title="WireGuard" Desc="{Binding Zapret.WireguardHint}"><Button Content="{Binding Zapret.WireguardStrategyName}" Command="{Binding Zapret.PickWireguardCmd}" Padding="14,6" Margin="0,0,14,0" MinWidth="170"/><Toggle Bind="Zapret.WireguardEnabled"/></Row>
    <TextBlock Text="Правило для сервера добавляется поверх пресета, когда вы подключаетесь, и снимается при отключении. Если обход включён, VPN не запустится без него. Смена стратегии переподключает VPN." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,2,0,14"/>
    <Row Icon="E7E8" Title="Запускать вместе с приложением" Desc="Пресет для сайтов включается при старте"><Toggle Bind="Cfg.ZapretAutostart"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
