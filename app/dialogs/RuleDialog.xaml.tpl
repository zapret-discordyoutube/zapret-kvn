<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel Width="420"><TextBlock Text="Тип" Style="{StaticResource Muted}"/><ComboBox ItemsSource="{Binding KindNames}" SelectedIndex="{Binding KindIndex, Mode=TwoWay}" HorizontalAlignment="Stretch" Margin="0,4,0,12"/>
    <TextBlock Text="Значение" Style="{StaticResource Muted}"/><TextBox Text="{Txt Match}" Hint="например, googlevideo.com" Margin="0,4,0,12"/>
    <TextBlock Text="Действие" Style="{StaticResource Muted}"/><ComboBox ItemsSource="{Binding ActionNames}" SelectedIndex="{Binding ActionIndex, Mode=TwoWay}" HorizontalAlignment="Stretch" Margin="0,4,0,0"/></StackPanel>
</UserControl>
