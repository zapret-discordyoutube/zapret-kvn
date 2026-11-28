<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="900">
    <TextBlock Text="Название" Style="{StaticResource Muted}"/><TextBox Text="{Txt Name}" IsEnabled="{Binding NameEditable}" Margin="0,4,0,10"/>
    <TextBlock Text="Описание" Style="{StaticResource Muted}"/><TextBox Text="{Txt Description}" Margin="0,4,0,10"/>
    <TextBlock Text="Аргументы winws2, по одному в строке (строка с # — комментарий)" Style="{StaticResource Muted}"/>
    <TextBox Text="{Txt Text}" AcceptsReturn="True" TextWrapping="NoWrap" Height="520" FontFamily="Consolas" ScrollViewer.HorizontalScrollBarVisibility="Auto" ScrollViewer.VerticalScrollBarVisibility="Auto" Margin="0,4,0,0"/>
  </StackPanel>
</UserControl>
