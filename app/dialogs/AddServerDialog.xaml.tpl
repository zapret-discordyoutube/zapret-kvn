<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="900">
    <TextBlock Text="Ссылка сервера (vless://, hysteria2://, naive+https:// и другие) или конфиг: WireGuard, AmneziaWG, config.json клиента naive" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <TextBox Text="{Txt Link}" Hint="Вставьте ссылку или текст конфига" AcceptsReturn="True" TextWrapping="Wrap" Height="200" Margin="0,6,0,0"/>
  </StackPanel>
</UserControl>
