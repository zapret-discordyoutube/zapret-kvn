<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <PageHeader Sub="Конфиг sing-box целиком: так, как его читает ядро">
      <Button Content="Вернуть стандартный" Command="{Binding Routing.ResetCmd}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Content="Проверить ядром" Command="{Binding Routing.CheckTextCmd}" Margin="0,0,8,0" Padding="14,6"/>
      <Button Style="{StaticResource PrimaryButton}" Content="Сохранить" Command="{Binding Routing.SaveTextCmd}" Padding="18,6"/>
    </PageHeader>
    <TextBox Grid.Row="1" Text="{Txt Routing.ConfigText}" AcceptsReturn="True" TextWrapping="NoWrap" FontFamily="Consolas" FontSize="12" ScrollViewer.HorizontalScrollBarVisibility="Auto" ScrollViewer.VerticalScrollBarVisibility="Auto"/>
    <TextBlock Grid.Row="2" Text="{Binding Routing.ConfigStatus}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,8,0,0"/>
  </Grid>
</UserControl>
