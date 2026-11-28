<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel Width="620">
    <TextBlock Text="{Binding Protocols}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <TextBox Text="{Txt Query}" Hint="Поиск по названию, автору и описанию" Margin="0,8,0,4"/>
    <TextBlock Text="{Binding Count}" Style="{StaticResource Muted}" Margin="0,0,0,4"/>
    <Border Style="{StaticResource Card}" Padding="0">
      <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single" Height="260">
        <ListView.ItemTemplate><DataTemplate><StackPanel Padding="4,6"><TextBlock Text="{Binding Name}" FontWeight="SemiBold"/><TextBlock Text="{Binding Sub}" Style="{StaticResource Muted}" TextWrapping="Wrap"/></StackPanel></DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
    <CheckBox Content="Своя стратегия" IsChecked="{Binding UseCustom, Mode=TwoWay}" Margin="0,10,0,4"/>
    <TextBox Text="{Txt Custom}" Visibility="{Vis UseCustom}" AcceptsReturn="True" TextWrapping="NoWrap" Height="100" FontFamily="Consolas" Hint="--lua-desync=..." ScrollViewer.HorizontalScrollBarVisibility="Auto"/>
    <TextBlock Text="{Binding Error}" Foreground="#E5484D" TextWrapping="Wrap" Margin="0,4,0,0"/>
  </StackPanel>
</UserControl>
