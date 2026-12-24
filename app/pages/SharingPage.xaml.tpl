<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Grid Margin="36,12,36,20">
    <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <PageHeader Title="Раздача обновлений" Sub="Кто обращался к этому компьютеру за файлами обновления и к кому ходили мы"><Button Content="Очистить" Command="{Binding Sharing.ClearCmd}" Padding="14,6"/></PageHeader>
    <Border Grid.Row="1" Style="{StaticResource Card}" Padding="20,14" Margin="0,0,0,12">
      <StackPanel>
        <TextBlock Text="{Binding Sharing.Line1}" TextWrapping="Wrap" IsTextSelectionEnabled="True"/>
        <TextBlock Text="{Binding Sharing.Line2}" TextWrapping="Wrap" IsTextSelectionEnabled="True" Margin="0,4,0,0"/>
        <TextBlock Text="{Binding Sharing.Notes}" Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,8,0,0" Visibility="{Vis Sharing.HasNotes}"/>
      </StackPanel>
    </Border>
    <TextBlock Grid.Row="2" Text="{Binding Sharing.Summary}" Style="{StaticResource Muted}" Margin="2,0,0,8"/>
    <Border Grid.Row="3" Style="{StaticResource Card}" Padding="6">
      <Grid>
        <ListView ItemsSource="{Binding Sharing.Rows}" SelectionMode="None">
          <ListView.ItemTemplate><DataTemplate>
            <StackPanel Orientation="Horizontal" Height="28"><TextBlock Text="{Binding Time}" Style="{StaticResource Mono}" Opacity="0.6" Width="70" VerticalAlignment="Center"/><TextBlock Text="{Binding Direction}" Width="70" VerticalAlignment="Center"/><TextBlock Text="{Binding Via}" Width="130" VerticalAlignment="Center" Opacity="0.8"/><TextBlock Text="{Binding Peer}" Style="{StaticResource Mono}" Width="150" VerticalAlignment="Center"/><TextBlock Text="{Binding What}" Width="320" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/><TextBlock Text="{Binding Size}" Width="80" VerticalAlignment="Center" Opacity="0.8"/><TextBlock Text="{Binding Result}" VerticalAlignment="Center" Opacity="0.8"/></StackPanel>
          </DataTemplate></ListView.ItemTemplate>
        </ListView>
        <TextBlock Text="Пока никто не обращался" Style="{StaticResource Muted}" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="{Vis Sharing.Empty}"/>
      </Grid>
    </Border>
  </Grid>
</UserControl>
