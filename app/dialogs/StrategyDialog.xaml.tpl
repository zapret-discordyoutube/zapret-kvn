<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Tag="wide" RowSpacing="6">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
    <TextBlock Text="{Binding Protocols}" Style="{StaticResource Muted}" TextWrapping="Wrap"/>
    <Grid Grid.Row="1" ColumnSpacing="12"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBox Text="{Txt Query}" Hint="Поиск по названию, автору и описанию"/>
      <TextBlock Grid.Column="1" Text="{Binding Count}" Style="{StaticResource Muted}" VerticalAlignment="Center"/>
    </Grid>
    <Grid Grid.Row="2" Margin="14,10,14,0" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="340"/><ColumnDefinition Width="150"/><ColumnDefinition Width="170"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
      <TextBlock Text="Название" Style="{StaticResource Muted}" FontWeight="SemiBold"/><TextBlock Grid.Column="1" Text="Тип" Style="{StaticResource Muted}" FontWeight="SemiBold"/><TextBlock Grid.Column="2" Text="Автор" Style="{StaticResource Muted}" FontWeight="SemiBold"/><TextBlock Grid.Column="3" Text="Описание" Style="{StaticResource Muted}" FontWeight="SemiBold"/>
    </Grid>
    <Border Grid.Row="4" Style="{StaticResource Card}" Padding="0">
      <ListView ItemsSource="{Binding Items}" SelectedItem="{Binding Selected, Mode=TwoWay}" SelectionMode="Single">
        <ListView.ItemContainerStyle><Style TargetType="ListViewItem"><Setter Property="MinHeight" Value="0"/><Setter Property="Padding" Value="14,0"/><Setter Property="Margin" Value="2,1"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/></Style></ListView.ItemContainerStyle>
        <ListView.ItemTemplate><DataTemplate>
          <Grid Height="38" ColumnSpacing="16"><Grid.ColumnDefinitions><ColumnDefinition Width="340"/><ColumnDefinition Width="150"/><ColumnDefinition Width="170"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <TextBlock Text="{Binding Name}" FontWeight="SemiBold" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="1" Text="{Binding LabelTitle}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="2" Text="{Binding Author}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
            <TextBlock Grid.Column="3" Text="{Binding Description}" Style="{StaticResource Muted}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
          </Grid>
        </DataTemplate></ListView.ItemTemplate>
      </ListView>
    </Border>
    <CheckBox Grid.Row="5" Content="Своя стратегия" IsChecked="{Binding UseCustom, Mode=TwoWay}" Margin="0,6,0,0"/>
    <StackPanel Grid.Row="6">
      <TextBox Text="{Txt Custom}" Visibility="{Vis UseCustom}" AcceptsReturn="True" TextWrapping="NoWrap" Height="110" FontFamily="Consolas" Hint="--lua-desync=..." ScrollViewer.HorizontalScrollBarVisibility="Auto"/>
      <TextBlock Text="{Binding Error}" Foreground="#E5484D" TextWrapping="Wrap" Margin="0,4,0,0"/>
    </StackPanel>
  </Grid>
</UserControl>
