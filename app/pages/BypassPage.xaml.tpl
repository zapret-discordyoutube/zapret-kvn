<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28" MaxWidth="820" HorizontalAlignment="Left">
    <PageHeader Sub="Адреса, которые вообще не заходят в адаптер TUN">
      <Button Style="{StaticResource PrimaryButton}" Content="Сохранить" Command="{Binding Routing.SaveBypassCmd}" Padding="18,6"/>
    </PageHeader>
    <TextBlock Text="Игры и сервисы, которым мешает любой туннель: их адреса уходят через обычную сетевую карту. Правило «напрямую» этого не делает: пакеты всё равно проходят через адаптер. Единица здесь — адрес или подсеть, программу в TUN исключить нельзя." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,0,0,10"/>
    <TextBox Text="{Txt Routing.BypassText}" AcceptsReturn="True" TextWrapping="NoWrap" Height="260" FontFamily="Consolas" Hint="203.0.113.7&#10;24.105.0.0/18&#10;2001:db8::/32" ScrollViewer.HorizontalScrollBarVisibility="Auto"/>
    <TextBlock Text="{Binding Routing.BypassNote}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,8,0,0"/>
  </StackPanel></ScrollViewer>
</UserControl>
