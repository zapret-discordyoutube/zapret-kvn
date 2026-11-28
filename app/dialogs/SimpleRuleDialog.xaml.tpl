<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="900">
    <TextBlock Text="Куда отправить" Style="{StaticResource Muted}"/>
    <ComboBox ItemsSource="{Binding Targets}" SelectedIndex="{Binding Target, Mode=TwoWay}" HorizontalAlignment="Stretch" Margin="0,4,0,10"/>
    <TextBlock Text="Сайты (по одному в строке: 2ip.ru, *.site.com, full:, keyword:, regexp:, geosite:)" Style="{StaticResource Muted}"/>
    <TextBox Text="{Txt Sites}" AcceptsReturn="True" Height="90" Margin="0,4,0,10"/>
    <TextBlock Text="IP-адреса и подсети (8.8.8.8, 24.105.0.0/18, geoip:ru)" Style="{StaticResource Muted}"/>
    <TextBox Text="{Txt Ips}" AcceptsReturn="True" Height="60" Margin="0,4,0,10"/>
    <TextBlock Text="Программы (telegram.exe или папка C:\Games\WoW\)" Style="{StaticResource Muted}"/>
    <TextBox Text="{Txt Programs}" AcceptsReturn="True" Height="60" Margin="0,4,0,10"/>
    <CheckBox Content="Кроме российских сайтов" IsChecked="{Binding ExceptRussian, Mode=TwoWay}" IsEnabled="{Binding CanExcept}"/>
    <TextBlock Text="{Binding Errors}" Foreground="#E5484D" TextWrapping="Wrap" Margin="0,8,0,0"/>
  </StackPanel>
</UserControl>
