<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <StackPanel MaxWidth="900">
    <TextBlock Text="{Binding Protocols}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <TextBox Text="{Txt Query}" Hint="Поиск по названию, автору и описанию" Margin="0,8,0,4"/>
    <TextBlock Text="{Binding Count}" Style="{StaticResource Muted}" Margin="0,0,0,4"/>
    <Border Style="{StaticResource Card}" Padding="0">
      <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single" Height="460">
        <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="12,0"/><Setter Property="Margin" Value="2,1"/></Style></ListView.ItemContainerStyle>
        <ListView.ItemTemplate><DataTemplate>
          <Grid Height="38" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="260"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="1" Text="{Binding Sub}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          </Grid>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
    <CheckBox Content="Своя стратегия" IsChecked="{Binding UseCustom, Mode=TwoWay}" Margin="0,10,0,4"/>
    <TextBox Text="{Txt Custom}" Visibility="{Vis UseCustom}" AcceptsReturn="True" TextWrapping="NoWrap" Height="100" FontFamily="Consolas" Hint="--lua-desync=..." ScrollViewer.HorizontalScrollBarVisibility="Auto"/>
    <TextBlock Text="{Binding Error}" Foreground="#E5484D" TextWrapping="Wrap" Margin="0,4,0,0"/>
  </StackPanel>
</UserControl>
