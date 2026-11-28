<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:ctl="using:Kvn.Ui.Controls">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <PageHeader Sub="Адреса, которые вообще не заходят в адаптер TUN">
      <Button Style="{StaticResource PrimaryButton}" Content="Сохранить" Command="{Binding Routing.SaveBypassCmd}" Padding="18,6"/>
    </PageHeader>
    <TextBlock Grid.Row="1" Text="Игры и сервисы, которым мешает любой туннель: их адреса уходят через обычную сетевую карту. Правило «напрямую» этого не делает: пакеты всё равно проходят через адаптер. Единица здесь — адрес или подсеть, программу в TUN исключить нельзя." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,0,0,10"/>
    <ctl:CodeEditor x:Name="Editor" Grid.Row="2" Language="plaintext" Minimap="False" Text="{Binding Routing.BypassText, Mode=TwoWay}"/>
    <TextBlock Grid.Row="3" Text="{Binding Routing.BypassNote}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,8,0,0"/>
  </Grid>
</UserControl>
