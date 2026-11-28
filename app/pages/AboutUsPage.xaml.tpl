<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="О нас" Sub="Бот с подпиской, каналы и главные ресурсы проекта"/>
    <TextBlock Text="Независимый клиент работает с любыми совместимыми профилями. Эти ссылки относятся только к проекту Zapret KVN." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="2,0,0,14"/>
    <TextBlock Text="Подписка" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <StackPanel x:Name="BotHost" Margin="0,0,0,18"/>
    <TextBlock Text="Каналы" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <StackPanel x:Name="ChannelsHost" Margin="0,0,0,18"/>
    <TextBlock Text="Ресурсы" Style="{StaticResource Section}" Margin="2,0,0,8"/>
    <StackPanel x:Name="ResourcesHost"/>
  </StackPanel></ScrollViewer>
</UserControl>
