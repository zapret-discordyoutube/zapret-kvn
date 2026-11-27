<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel Width="460">
    <TextBlock Text="Ссылка (vless://, hysteria2://, trojan://, ss://…)" Style="{StaticResource Muted}"/>
    <TextBox Text="{Txt Link}" Hint="Вставьте ссылку: поля заполнятся сами" Margin="0,4,0,12"/>
    <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="170"/></Grid.ColumnDefinitions>
      <StackPanel><TextBlock Text="Название" Style="{StaticResource Muted}"/><TextBox Text="{Txt Name}" Margin="0,4,0,12"/></StackPanel>
      <StackPanel Grid.Column="2"><TextBlock Text="Протокол" Style="{StaticResource Muted}"/><ComboBox ItemsSource="{Binding ProtoNames}" SelectedIndex="{Binding ProtoIndex, Mode=TwoWay}" HorizontalAlignment="Stretch" Margin="0,4,0,12"/></StackPanel></Grid>
    <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="12"/><ColumnDefinition Width="110"/></Grid.ColumnDefinitions>
      <StackPanel><TextBlock Text="Адрес" Style="{StaticResource Muted}"/><TextBox Text="{Txt Address}" Margin="0,4,0,12"/></StackPanel>
      <StackPanel Grid.Column="2"><TextBlock Text="Порт" Style="{StaticResource Muted}"/><TextBox Text="{Txt PortText}" Margin="0,4,0,12"/></StackPanel></Grid>
    <TextBlock Text="SNI" Style="{StaticResource Muted}"/><TextBox Text="{Txt Sni}" Margin="0,4,0,0"/>
  </StackPanel>
</UserControl>
